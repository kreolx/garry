using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed record SnowDeltaRecord(
    long WorldSeed,
    int GeneratorVersion,
    int ChunkX,
    int ChunkY,
    int TileX,
    int TileY,
    SnowCoverState State,
    int ClearedPermyriad,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? RestoreAtUtc);

public sealed record PlayerCheckpointRecord(
    Guid PlayerId,
    string DistrictId,
    string? InstanceId,
    int ChunkX,
    int ChunkY,
    double PosX,
    double PosY,
    string? InteriorId,
    long FencingSessionId,
    DateTimeOffset UpdatedAtUtc);

public interface IWorldPersistenceStore
{
    Task<IReadOnlyList<SnowDeltaRecord>> LoadSnowDeltasAsync(
        long worldSeed,
        int chunkX,
        int chunkY,
        CancellationToken cancellationToken = default);

    Task SaveSnowDeltasAsync(
        IReadOnlyList<SnowDeltaRecord> deltas,
        CancellationToken cancellationToken = default);

    Task<PlayerCheckpointRecord?> LoadPlayerCheckpointAsync(
        Guid playerId,
        CancellationToken cancellationToken = default);

    Task SavePlayerCheckpointAsync(
        PlayerCheckpointRecord checkpoint,
        CancellationToken cancellationToken = default);
}

public static class WorldPersistenceStoreRegistration
{
    public static IServiceCollection AddWorldPersistenceStore(this IServiceCollection services)
    {
        services.TryAddSingleton<IWorldPersistenceStore>(sp =>
            EconomyStoreRegistration.IsInMemory(sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>())
                ? new InMemoryWorldPersistenceStore()
                : ActivatorUtilities.CreateInstance<EfWorldPersistenceStore>(sp));
        return services;
    }
}

public sealed class InMemoryWorldPersistenceStore : IWorldPersistenceStore
{
    private readonly object _gate = new();
    private readonly Dictionary<(long Seed, int ChunkX, int ChunkY, int TileX, int TileY), SnowDeltaRecord> _snow = new();
    private readonly Dictionary<Guid, PlayerCheckpointRecord> _checkpoints = new();

    public Task<IReadOnlyList<SnowDeltaRecord>> LoadSnowDeltasAsync(long worldSeed, int chunkX, int chunkY, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            IReadOnlyList<SnowDeltaRecord> result = _snow.Values
                .Where(x => x.WorldSeed == worldSeed && x.ChunkX == chunkX && x.ChunkY == chunkY)
                .ToArray();
            return Task.FromResult(result);
        }
    }

    public Task SaveSnowDeltasAsync(IReadOnlyList<SnowDeltaRecord> deltas, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            foreach (var delta in deltas)
            {
                _snow[(delta.WorldSeed, delta.ChunkX, delta.ChunkY, delta.TileX, delta.TileY)] = delta;
            }
        }

        return Task.CompletedTask;
    }

    public Task<PlayerCheckpointRecord?> LoadPlayerCheckpointAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_checkpoints.GetValueOrDefault(playerId));
        }
    }

    public Task SavePlayerCheckpointAsync(PlayerCheckpointRecord checkpoint, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _checkpoints[checkpoint.PlayerId] = checkpoint;
        }

        return Task.CompletedTask;
    }
}

public sealed class EfWorldPersistenceStore(
    IDbContextFactory<HogsmeadeDbContext> contextFactory,
    ILogger<EfWorldPersistenceStore>? logger = null) : IWorldPersistenceStore
{
    public async Task<IReadOnlyList<SnowDeltaRecord>> LoadSnowDeltasAsync(
        long worldSeed,
        int chunkX,
        int chunkY,
        CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.SnowDeltas
            .AsNoTracking()
            .Where(x => x.WorldSeed == worldSeed && x.ChunkX == chunkX && x.ChunkY == chunkY)
            .Select(x => new SnowDeltaRecord(
                x.WorldSeed,
                x.GeneratorVersion,
                x.ChunkX,
                x.ChunkY,
                x.TileX,
                x.TileY,
                x.State,
                x.ClearedPermyriad,
                x.UpdatedAtUtc,
                x.RestoreAtUtc))
            .ToArrayAsync(cancellationToken);
    }

    public async Task SaveSnowDeltasAsync(IReadOnlyList<SnowDeltaRecord> deltas, CancellationToken cancellationToken = default)
    {
        if (deltas.Count == 0)
        {
            return;
        }

        foreach (var group in deltas.GroupBy(x => (x.WorldSeed, x.ChunkX, x.ChunkY)))
        {
            await PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
            {
                var existing = await db.SnowDeltas
                    .Where(x => x.WorldSeed == group.Key.WorldSeed && x.ChunkX == group.Key.ChunkX && x.ChunkY == group.Key.ChunkY)
                    .ToListAsync(ct);

                foreach (var record in group)
                {
                    var row = existing.FirstOrDefault(x => x.TileX == record.TileX && x.TileY == record.TileY);
                    if (row is null)
                    {
                        row = new SnowDelta
                        {
                            Id = Guid.NewGuid(),
                            WorldSeed = record.WorldSeed,
                            ChunkX = record.ChunkX,
                            ChunkY = record.ChunkY,
                            TileX = record.TileX,
                            TileY = record.TileY,
                        };
                        db.SnowDeltas.Add(row);
                    }

                    row.GeneratorVersion = record.GeneratorVersion;
                    row.State = record.State;
                    row.ClearedPermyriad = record.ClearedPermyriad;
                    row.UpdatedAtUtc = record.UpdatedAtUtc;
                    row.RestoreAtUtc = record.RestoreAtUtc;
                }

                await db.SaveChangesAsync(ct);
                return true;
            }, logger, cancellationToken);
        }
    }

    public async Task<PlayerCheckpointRecord?> LoadPlayerCheckpointAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.PlayerCheckpoints
            .AsNoTracking()
            .Where(x => x.PlayerId == playerId)
            .Select(x => new PlayerCheckpointRecord(
                x.PlayerId,
                x.DistrictId,
                x.InstanceId,
                x.ChunkX,
                x.ChunkY,
                x.PosX,
                x.PosY,
                x.InteriorId,
                x.FencingSessionId,
                x.UpdatedAtUtc))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public Task SavePlayerCheckpointAsync(PlayerCheckpointRecord checkpoint, CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var row = await db.PlayerCheckpoints.SingleOrDefaultAsync(x => x.PlayerId == checkpoint.PlayerId, ct);
            if (row is null)
            {
                await EfEconomyStore.EnsureAccountAsync(db, checkpoint.PlayerId, null, checkpoint.UpdatedAtUtc, ct);
                row = new PlayerCheckpoint { PlayerId = checkpoint.PlayerId };
                db.PlayerCheckpoints.Add(row);
            }

            row.DistrictId = checkpoint.DistrictId;
            row.InstanceId = checkpoint.InstanceId;
            row.ChunkX = checkpoint.ChunkX;
            row.ChunkY = checkpoint.ChunkY;
            row.PosX = checkpoint.PosX;
            row.PosY = checkpoint.PosY;
            row.InteriorId = checkpoint.InteriorId;
            row.FencingSessionId = checkpoint.FencingSessionId;
            row.UpdatedAtUtc = checkpoint.UpdatedAtUtc;
            await db.SaveChangesAsync(ct);
            return true;
        }, logger, cancellationToken);
    }
}
