using System.Text.Json;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.MiniGames;
using Hogsmeade.Server.Modules.MiniGames.Time;

namespace Hogsmeade.Tests.MiniGames;

public sealed class ManualMiniGameClock : IMiniGameClock
{
    public DateTimeOffset UtcNow { get; private set; } = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    public long ServerTick { get; private set; } = 1000;

    public void AdvanceSeconds(double seconds) => Advance(TimeSpan.FromSeconds(seconds));

    public void Advance(TimeSpan delta)
    {
        UtcNow += delta;
        ServerTick += (long)Math.Round(delta.TotalSeconds * 20, MidpointRounding.AwayFromZero);
    }

    public void AdvanceTicks(long ticks)
    {
        ServerTick += ticks;
        UtcNow += TimeSpan.FromSeconds(ticks / 20.0);
    }
}

public sealed class MiniGameTestHarness
{
    private ulong _nextSeed = 42;

    public MiniGameTestHarness(MiniGamesOptions? options = null, Func<ulong>? seedFactory = null)
    {
        Options = options ?? new MiniGamesOptions();
        Clock = new ManualMiniGameClock();
        Manager = new MiniGameManager(Options, Clock, seedFactory ?? (() => _nextSeed++));
    }

    public MiniGamesOptions Options { get; }

    public ManualMiniGameClock Clock { get; }

    public MiniGameManager Manager { get; }

    public MiniGameJoinResult JoinGobstones(string p1 = "alice", string p2 = "bob", ulong? seed = null)
    {
        var first = Manager.Join(p1, MiniGameKind.Gobstones, new MiniGameJoinRequest(Seed: seed));
        Assert.True(first.Success, first.Message);
        if (first.State!.StateJson.Contains("\"phase\":\"waiting\"", StringComparison.Ordinal))
        {
            var second = Manager.Join(p2, MiniGameKind.Gobstones, new MiniGameJoinRequest(TableId: ReadTableId(first), Seed: seed));
            Assert.True(second.Success, second.Message);
            return second;
        }

        return first;
    }

    public MiniGameJoinResult JoinSnapPvp(string p1 = "alice", string p2 = "bob", ulong seed = 7, int deckSize = 12)
    {
        var first = Manager.Join(p1, MiniGameKind.ExplodingSnap, new MiniGameJoinRequest(Seed: seed, DeckSize: deckSize));
        Assert.True(first.Success, first.Message);
        var second = Manager.Join(p2, MiniGameKind.ExplodingSnap, new MiniGameJoinRequest(TableId: ReadTableId(first), Seed: seed, DeckSize: deckSize));
        Assert.True(second.Success, second.Message);
        return second;
    }

    public MiniGameJoinResult JoinSnapSolo(string playerId = "alice", ulong seed = 7, int deckSize = 12) =>
        Manager.Join(playerId, MiniGameKind.ExplodingSnap, new MiniGameJoinRequest(VsNpc: true, Seed: seed, DeckSize: deckSize));

    public MiniGameJoinResult JoinChess(string playerId = "alice", string? puzzleId = null, ulong seed = 11) =>
        Manager.Join(playerId, MiniGameKind.WizardChess, new MiniGameJoinRequest(PuzzleId: puzzleId, Seed: seed));

    public static string ReadTableId(MiniGameJoinResult result)
    {
        using var doc = JsonDocument.Parse(result.State!.StateJson);
        return doc.RootElement.GetProperty("matchId").GetString()!;
    }

    public static JsonDocument ParseState(MiniGameStateSnapshot snapshot) => JsonDocument.Parse(snapshot.StateJson);

    public static string? ReadActivePlayer(MiniGameStateSnapshot snapshot)
    {
        using var doc = ParseState(snapshot);
        return doc.RootElement.GetProperty("turn").GetProperty("playerId").GetString();
    }

    public static string ReadPhase(MiniGameStateSnapshot snapshot)
    {
        using var doc = ParseState(snapshot);
        return doc.RootElement.GetProperty("phase").GetString()!;
    }

    public static MiniGameStateSnapshot StateOf(MiniGameManager manager, string playerId, string matchId) =>
        manager.GetPersonalizedState(playerId, matchId)!;
}
