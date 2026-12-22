using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Progression;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Persistence.Stores;
using Hogsmeade.Tests.Realtime;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.Integration;

public sealed class RealtimeProgressionTests
{
    [Fact]
    public async Task SelectProgressionSpell_AppliesPersistedLevel_LearnsSpell_AndBroadcastsLevelDeltaToOtherPlayers()
    {
        using var server = new RealtimeServerFixture();

        // The fixture overrides Persistence:Provider late (ConfigureAppConfiguration); the store
        // must still resolve in-memory because the decision is made at resolution time.
        Assert.IsType<InMemoryProgressionStore>(server.Factory.Services.GetRequiredService<IProgressionStore>());
        var (cookie, accountId, _) = await server.LoginAsync("ProgAlice");
        await using var alice = await server.ConnectAsync(cookie);
        await alice.HelloAsync();
        await alice.JoinAsync();
        await using var bob = await server.ConnectAndJoinAsync("ProgBob");

        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server, bob.PlayerId, new Vector2(956f, 1040f));
        await Task.Delay(200);

        // Direct awards persist progression but do not touch the realtime runtime;
        // the realtime SelectProgressionSpell applies the persisted level.
        var progression = server.Factory.Services.GetRequiredService<IProgressionService>();
        var awardKey = $"realtime-progression-{Guid.NewGuid():N}";
        var award = await progression.AwardExperienceAsync(accountId, 100, awardKey);
        Assert.True(award.Success, $"{award.ErrorCode}: {award.Message}");
        Assert.Equal(1, award.State.Level);
        Assert.NotNull(award.State.PendingOffer);
        var offer = award.State.PendingOffer!;
        var choice = offer.SpellChoices[0];
        Assert.Equal(3, offer.SpellChoices.Count);

        await alice.SendAsync(MessageType.SelectProgressionSpell, new SelectProgressionSpell
        {
            OfferId = offer.OfferId,
            SpellId = choice.SpellId,
        }, requestId: "select-progression");

        var progressionState = await alice.WaitForAsync(
            MessageType.ProgressionState,
            ProgressionState.Parser,
            state => state.Level == 1,
            TimeSpan.FromSeconds(10));
        Assert.Equal(string.Empty, progressionState.OfferId);
        Assert.Equal(100UL, progressionState.TotalExperience);
        Assert.Equal(0UL, progressionState.Experience);
        Assert.Equal(150UL, progressionState.ExperienceRequired);

        var magic = await alice.WaitForAsync(
            MessageType.MagicState,
            MagicState.Parser,
            state => state.Spells.Any(spell => spell.SpellId == choice.SpellId && spell.Learned),
            TimeSpan.FromSeconds(10));
        Assert.Equal(choice.SpellId, magic.Spells.Single(spell => spell.SpellId == choice.SpellId).SpellId);

        // The runtime player now carries the persisted level.
        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var runtime = simulation.GetPlayer(alice.PlayerId)!;
        lock (runtime.Gate)
        {
            Assert.Equal(1, runtime.Level);
        }

        // Bob must observe the level change as a NON-FULL delta snapshot (PlayerSnapshotMarker
        // participates in change detection). Skipped frames are scanned first to avoid races.
        var delta = await WaitForLevelDeltaAsync(bob, alice.PlayerId, expectedLevel: 1);
        Assert.False(delta.IsFull);
        var aliceState = delta.Players.Single(player => player.PlayerId == alice.PlayerId);
        Assert.Equal(1u, aliceState.Level);

        // Inventory is persisted once and visible through the economy service.
        var economy = server.Factory.Services.GetRequiredService<IEconomyService>();
        var inventory = await economy.GetInventoryAsync(accountId);
        var learned = Assert.Single(inventory, item => item.ItemId == $"spell_{choice.SpellId}");
        Assert.Equal(1, learned.Quantity);
    }

    private static async Task<Snapshot> WaitForLevelDeltaAsync(WsTestClient client, string playerId, uint expectedLevel)
    {
        var buffered = client.Skipped
            .Where(envelope => envelope.Type == MessageType.Snapshot)
            .Select(envelope => Snapshot.Parser.ParseFrom(envelope.Payload))
            .FirstOrDefault(snapshot =>
                !snapshot.IsFull
                && snapshot.Players.Any(player => player.PlayerId == playerId && player.Level == expectedLevel));
        if (buffered is not null)
        {
            return buffered;
        }

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var envelope = await client.ReceiveAsync(deadline - DateTime.UtcNow);
            if (envelope is null)
            {
                break;
            }

            if (envelope.Type != MessageType.Snapshot)
            {
                client.Skipped.Add(envelope);
                continue;
            }

            var snapshot = Snapshot.Parser.ParseFrom(envelope.Payload);
            if (!snapshot.IsFull
                && snapshot.Players.Any(player => player.PlayerId == playerId && player.Level == expectedLevel))
            {
                return snapshot;
            }
        }

        throw new TimeoutException(
            $"Did not receive a non-full snapshot with {playerId} at level {expectedLevel}. "
            + $"Skipped: {string.Join(", ", client.Skipped.Select(s => s.Type))}.");
    }

    private static void PlacePlayer(RealtimeServerFixture server, string playerId, Vector2 position)
    {
        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(playerId) ?? throw new InvalidOperationException("Player not found.");
        lock (player.Gate)
        {
            player.Position = position;
            player.InteriorId = string.Empty;
            player.PendingInput = null;
            player.Velocity = Vector2.Zero;
            player.Moving = false;
            player.PushRemainingPx = 0f;
            simulation.SyncWorldState(player, updateSafeState: true);
        }
    }
}
