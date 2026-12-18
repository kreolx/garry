using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.World;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.World;

public sealed class WorldHandoffTests
{
    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow += delta;
    }

    private sealed class ControllableCatalog : IWorldCatalog
    {
        private readonly InMemoryWorldCatalog _inner = new();
        public bool DenyOwnership { get; set; }
        public bool ThrowOnOwnership { get; set; }

        public Task RegisterOrUpdateInstanceAsync(WorldInstanceCatalogEntry instance, TimeSpan ttl, CancellationToken cancellationToken = default) =>
            _inner.RegisterOrUpdateInstanceAsync(instance, ttl, cancellationToken);

        public Task RemoveInstanceAsync(string instanceId, CancellationToken cancellationToken = default) =>
            _inner.RemoveInstanceAsync(instanceId, cancellationToken);

        public Task<IReadOnlyList<WorldInstanceCatalogEntry>> GetDistrictInstancesAsync(DistrictKey district, CancellationToken cancellationToken = default) =>
            _inner.GetDistrictInstancesAsync(district, cancellationToken);

        public Task UpsertPlayerPresenceAsync(PlayerPresenceEntry presence, CancellationToken cancellationToken = default) =>
            _inner.UpsertPlayerPresenceAsync(presence, cancellationToken);

        public Task RemovePlayerPresenceAsync(string playerId, CancellationToken cancellationToken = default) =>
            _inner.RemovePlayerPresenceAsync(playerId, cancellationToken);

        public Task<IReadOnlyList<PlayerPresenceEntry>> GetInstancePresenceAsync(string instanceId, CancellationToken cancellationToken = default) =>
            _inner.GetInstancePresenceAsync(instanceId, cancellationToken);

        public Task<bool> TryAcquireOwnershipAsync(string instanceId, string ownerNodeId, TimeSpan ttl, CancellationToken cancellationToken = default)
        {
            if (ThrowOnOwnership)
            {
                throw new InvalidOperationException("Simulated Redis outage");
            }

            return DenyOwnership ? Task.FromResult(false) : _inner.TryAcquireOwnershipAsync(instanceId, ownerNodeId, ttl, cancellationToken);
        }

        public Task ReleaseOwnershipAsync(string instanceId, string ownerNodeId, CancellationToken cancellationToken = default) =>
            _inner.ReleaseOwnershipAsync(instanceId, ownerNodeId, cancellationToken);
    }

    private static (WorldDirector Director, ControllableCatalog Catalog, FakeTimeProvider Time) CreateDirector(
        int limit = 50,
        int maxInstances = 1024)
    {
        var time = new FakeTimeProvider();
        var catalog = new ControllableCatalog();
        var options = Options.Create(new WorldOptions
        {
            InstancePlayerLimit = limit,
            MaxInstancesPerDistrict = maxInstances,
            TransferTokenTtlSeconds = 30,
            WorldSeed = 77L,
            GeneratorVersion = 2,
            NodeId = "node-a",
        });
        var director = new WorldDirector(options, new InstanceRegistry(), catalog, time);
        return (director, catalog, time);
    }

    [Fact]
    public async Task Handoff_Begin_InvalidatesOldFencing_AndComplete_ActivatesTarget()
    {
        var (director, catalog, _) = CreateDirector();
        await director.JoinWorldAsync("p1");
        var safePos = new Vector2(2030f, 1024f);
        director.UpdatePlayerState("p1", 1UL, safePos, null);

        var begin = await director.BeginHandoffAsync("p1", "d_1_0", 1UL, safePos);

        Assert.True(begin.Success);
        var ticket = begin.Value!;
        Assert.Equal(2UL, ticket.FencingSessionId);
        Assert.Equal("d_1_0:i0", ticket.TargetInstanceId);
        Assert.Equal(4, ticket.DistrictOriginChunkX);
        Assert.Equal(0, ticket.DistrictOriginChunkY);
        Assert.Equal(64, ticket.TransferToken.Length);
        Assert.Equal(77L, ticket.WorldSeed);
        Assert.Equal(2u, ticket.GeneratorVersion);

        Assert.False(director.TryValidateFencing("p1", 1UL, out var staleError));
        Assert.Equal(ErrorCode.StaleFencingSession, staleError.Code);
        Assert.Equal(WorldInstanceStatus.Sleeping, director.GetInstance("d_0_0:i0")!.Status);
        Assert.Equal(1, director.GetInstance("d_1_0:i0")!.ReservedCount);

        var oldMove = director.UpdatePlayerState("p1", 1UL, new Vector2(9999f, 9999f), null);
        Assert.False(oldMove.Success);
        Assert.Equal(ErrorCode.StaleFencingSession, oldMove.Error.Code);

        var complete = await director.CompleteHandoffAsync(ticket.TransferId, ticket.TransferToken, 2UL);

        Assert.True(complete.Success);
        Assert.Equal("d_1_0:i0", complete.Value!.InstanceId);
        Assert.Equal(2UL, complete.Value.FencingSessionId);
        Assert.Equal(ticket.SpawnPoint, complete.Value.SpawnPoint);
        Assert.Equal(WorldInstanceStatus.Active, director.GetInstance("d_1_0:i0")!.Status);
        Assert.Equal(1, director.GetInstance("d_1_0:i0")!.PlayerCount);
        Assert.Equal(0, director.GetInstance("d_1_0:i0")!.ReservedCount);
        Assert.Empty(director.GetInstancePlayers("d_0_0:i0"));
        Assert.Single(director.GetInstancePlayers("d_1_0:i0"));

        var presence = await catalog.GetInstancePresenceAsync("d_1_0:i0");
        Assert.Single(presence);
        Assert.Equal(2UL, presence[0].FencingSessionId);
    }

    [Fact]
    public async Task Handoff_Token_IsSingleUse_EvenUnderConcurrentCompletion()
    {
        var (director, _, _) = CreateDirector();
        await director.JoinWorldAsync("p1");
        var ticket = (await director.BeginHandoffAsync("p1", "d_1_0", 1UL, new Vector2(2048f, 1000f))).Value!;

        var completions = await Task.WhenAll(
            Task.Run(() => director.CompleteHandoffAsync(ticket.TransferId, ticket.TransferToken, 2UL)),
            Task.Run(() => director.CompleteHandoffAsync(ticket.TransferId, ticket.TransferToken, 2UL)));

        Assert.Equal(1, completions.Count(c => c.Success));
        Assert.Equal(1, completions.Count(c => !c.Success && c.Error.Code == ErrorCode.TransferTokenInvalid));
        Assert.Single(director.GetInstancePlayers("d_1_0:i0"));
        Assert.Equal(1, director.ActivePlayerCount);

        var replay = await director.CompleteHandoffAsync(ticket.TransferId, ticket.TransferToken, 2UL);
        Assert.False(replay.Success);
        Assert.Equal(ErrorCode.TransferTokenInvalid, replay.Error.Code);
    }

    [Fact]
    public async Task Handoff_WrongTokenOrWrongFencing_IsRejected()
    {
        var (director, _, _) = CreateDirector();
        await director.JoinWorldAsync("p1");
        var ticket = (await director.BeginHandoffAsync("p1", "d_1_0", 1UL, new Vector2(2048f, 1000f))).Value!;

        var badHex = await director.CompleteHandoffAsync(ticket.TransferId, "not-hex", 2UL);
        Assert.False(badHex.Success);
        Assert.Equal(ErrorCode.TransferTokenInvalid, badHex.Error.Code);

        var wrongToken = await director.CompleteHandoffAsync(ticket.TransferId, new string('A', 64), 2UL);
        Assert.False(wrongToken.Success);
        Assert.Equal(ErrorCode.TransferTokenInvalid, wrongToken.Error.Code);

        var wrongFencing = await director.CompleteHandoffAsync(ticket.TransferId, ticket.TransferToken, 1UL);
        Assert.False(wrongFencing.Success);
        Assert.Equal(ErrorCode.StaleFencingSession, wrongFencing.Error.Code);

        var valid = await director.CompleteHandoffAsync(ticket.TransferId, ticket.TransferToken, 2UL);
        Assert.True(valid.Success);
    }

    [Fact]
    public async Task Handoff_ExpiredToken_RollsBackToLastSafeState()
    {
        var (director, _, time) = CreateDirector();
        await director.JoinWorldAsync("p1");
        var safePos = new Vector2(1980f, 900f);
        director.UpdatePlayerState("p1", 1UL, safePos, null);
        var ticket = (await director.BeginHandoffAsync("p1", "d_1_0", 1UL, safePos)).Value!;

        time.Advance(TimeSpan.FromSeconds(31));
        var complete = await director.CompleteHandoffAsync(ticket.TransferId, ticket.TransferToken, 2UL);

        Assert.False(complete.Success);
        Assert.Equal(ErrorCode.TransferTokenInvalid, complete.Error.Code);

        var player = director.GetPlayer("p1")!;
        Assert.False(player.IsInTransit);
        Assert.Equal("d_0_0:i0", player.InstanceId);
        Assert.Equal(safePos, player.Position);
        Assert.Equal(WorldInstanceStatus.Active, director.GetInstance("d_0_0:i0")!.Status);
        Assert.Equal(WorldInstanceStatus.Sleeping, director.GetInstance("d_1_0:i0")!.Status);
        Assert.Equal(0, director.GetInstance("d_1_0:i0")!.ReservedCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handoff_OwnershipLockFailureOrException_RollsBackToSourceSafeState(bool throwOnOwnership)
    {
        var (director, catalog, _) = CreateDirector();
        await director.JoinWorldAsync("p1");
        var safePos = new Vector2(1900f, 1100f);
        director.UpdatePlayerState("p1", 1UL, safePos, null);

        catalog.DenyOwnership = !throwOnOwnership;
        catalog.ThrowOnOwnership = throwOnOwnership;

        var begin = await director.BeginHandoffAsync("p1", "d_1_0", 1UL, safePos);

        Assert.False(begin.Success);
        Assert.Equal(ErrorCode.Conflict, begin.Error.Code);

        var player = director.GetPlayer("p1")!;
        Assert.False(player.IsInTransit);
        Assert.Equal("d_0_0:i0", player.InstanceId);
        Assert.Equal(1UL, player.FencingSessionId);
        Assert.Equal(safePos, player.Position);
        Assert.True(director.TryValidateFencing("p1", 1UL, out _));
        Assert.Equal(WorldInstanceStatus.Sleeping, director.GetInstance("d_1_0:i0")!.Status);
        Assert.Equal(0, director.GetInstance("d_1_0:i0")!.ReservedCount);
    }

    [Fact]
    public async Task Handoff_TargetDistrictFull_LeavesPlayerUntouchedInSafeState()
    {
        var (director, _, _) = CreateDirector(limit: 2, maxInstances: 1);
        await director.JoinWorldAsync("p1");
        await director.JoinWorldAsync("other1", "d_1_0");
        await director.JoinWorldAsync("other2", "d_1_0");

        var safePos = new Vector2(2010f, 1000f);
        var begin = await director.BeginHandoffAsync("p1", "d_1_0", 1UL, safePos);

        Assert.False(begin.Success);
        Assert.Equal(ErrorCode.InstanceFull, begin.Error.Code);

        var player = director.GetPlayer("p1")!;
        Assert.Equal("d_0_0:i0", player.InstanceId);
        Assert.Equal(1UL, player.FencingSessionId);
        Assert.False(player.IsInTransit);
        Assert.Single(director.GetInstancePlayers("d_0_0:i0"));
    }

    [Fact]
    public async Task Handoff_Abort_ChecksOwnership_RestoresSafeState_AndInvalidatesToken()
    {
        var (director, _, _) = CreateDirector();
        await director.JoinWorldAsync("p1");
        await director.JoinWorldAsync("attacker");
        var safePos = new Vector2(1950f, 1000f);
        director.UpdatePlayerState("p1", 1UL, safePos, null);
        var ticket = (await director.BeginHandoffAsync("p1", "d_1_0", 1UL, safePos)).Value!;

        var foreignAbort = await director.AbortHandoffAsync("attacker", ticket.TransferId);
        Assert.False(foreignAbort.Success);
        Assert.Equal(ErrorCode.PermissionDenied, foreignAbort.Error.Code);
        Assert.True(director.GetPlayer("p1")!.IsInTransit);

        var abort = await director.AbortHandoffAsync("p1", ticket.TransferId);
        Assert.True(abort.Success);

        var player = director.GetPlayer("p1")!;
        Assert.False(player.IsInTransit);
        Assert.Equal("d_0_0:i0", player.InstanceId);
        Assert.Equal(safePos, player.Position);
        Assert.Equal(2UL, player.FencingSessionId);

        var complete = await director.CompleteHandoffAsync(ticket.TransferId, ticket.TransferToken, 2UL);
        Assert.False(complete.Success);
        Assert.Equal(ErrorCode.TransferTokenInvalid, complete.Error.Code);
    }

    [Fact]
    public async Task Handoff_ToNegativeDistrict_ComputesOriginAndWalkableSpawn()
    {
        var (director, _, _) = CreateDirector();
        await director.JoinWorldAsync("p1");
        var transition = new Vector2(-2f, -16382f);
        var ticket = (await director.BeginHandoffAsync("p1", "d_-1_-2", 1UL, transition)).Value!;

        Assert.Equal(-4, ticket.DistrictOriginChunkX);
        Assert.Equal(-8, ticket.DistrictOriginChunkY);
        Assert.Equal("d_-1_-2:i0", ticket.TargetInstanceId);

        var complete = await director.CompleteHandoffAsync(ticket.TransferId, ticket.TransferToken, 2UL);
        Assert.True(complete.Success);

        var spawn = complete.Value!.SpawnPoint;
        Assert.Equal(ticket.SpawnPoint, spawn);
        Assert.InRange(spawn.X, -16384f, -0.001f);
        Assert.InRange(spawn.Y, -32768f, -16384.001f);
        Assert.True(Vector2.Distance(spawn, transition) < 256f);
        Assert.NotEqual(ChunkGenerator.GetDistrictSpawnPoint(new DistrictKey(-1, -2)), spawn);

        var (chunkX, chunkY) = WorldMath.ChunkFromWorld(spawn.X, spawn.Y);
        var chunk = new ChunkGenerator().Generate(77L, 2, chunkX, chunkY);
        Assert.True(WorldCollision.IsCircleFree(spawn, 10f, chunk.Collisions));
    }

    [Fact]
    public async Task ExecuteWithFencing_RejectsStaleCommandsAtomically()
    {
        var (director, _, _) = CreateDirector();
        await director.JoinWorldAsync("p1");

        var stale = director.ExecuteWithFencing("p1", 0UL, _ => 42);
        Assert.False(stale.Success);
        Assert.Equal(ErrorCode.StaleFencingSession, stale.Error.Code);

        var ticket = (await director.BeginHandoffAsync("p1", "d_1_0", 1UL, new Vector2(2048f, 1000f))).Value!;
        await director.CompleteHandoffAsync(ticket.TransferId, ticket.TransferToken, 2UL);

        var oldSession = director.ExecuteWithFencing("p1", 1UL, _ => 42);
        Assert.False(oldSession.Success);
        Assert.Equal(ErrorCode.StaleFencingSession, oldSession.Error.Code);

        var current = director.ExecuteWithFencing("p1", 2UL, p => p.InstanceId);
        Assert.True(current.Success);
        Assert.Equal("d_1_0:i0", current.Value);
    }
}
