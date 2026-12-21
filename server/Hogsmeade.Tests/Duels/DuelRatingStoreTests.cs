using Hogsmeade.Server.Modules.Duels;
using Hogsmeade.Server.Persistence.Stores;

namespace Hogsmeade.Tests.Duels;

public sealed class DuelRatingStoreTests
{
    [Fact]
    public async Task GetAsync_MissingPlayer_ReturnsNull()
    {
        var store = new InMemoryDuelRatingStore();

        Assert.Null(await store.GetAsync("p_missing"));
        Assert.Empty(await store.GetAllAsync());
    }

    [Fact]
    public async Task EnsureAsync_NewPlayer_CreatesDefaultRatingWithDisplayName()
    {
        var store = new InMemoryDuelRatingStore();

        var ensured = await store.EnsureAsync("p_a", "Alice");

        Assert.Equal("p_a", ensured.PlayerId);
        Assert.Equal("Alice", ensured.DisplayName);
        Assert.Equal(DuelService.DefaultRating, ensured.Rating);
        Assert.Equal(0, ensured.Wins);
        Assert.Equal(0, ensured.Losses);
        Assert.Equal(ensured, await store.GetAsync("p_a"));
    }

    [Fact]
    public async Task EnsureAsync_EmptyOrNullName_DoesNotOverwriteStoredNameOrStats()
    {
        var store = new InMemoryDuelRatingStore();
        await store.EnsureAsync("p_a", "Alice");
        await store.RecordResultAsync("p_a", "Alice", "p_b", "Bob", DuelService.WinnerRatingDelta);

        var emptyName = await store.EnsureAsync("p_a", string.Empty);
        var nullName = await store.EnsureAsync("p_a", null!);
        var renamed = await store.EnsureAsync("p_a", "AliceRenamed");

        Assert.Equal("Alice", emptyName.DisplayName);
        Assert.Equal("Alice", nullName.DisplayName);
        Assert.Equal("AliceRenamed", renamed.DisplayName);
        Assert.Equal(1025, renamed.Rating);
        Assert.Equal(1, renamed.Wins);
        Assert.Equal(0, renamed.Losses);
        Assert.Equal(renamed, await store.GetAsync("p_a"));
    }

    [Fact]
    public async Task RecordResultAsync_UpdatesWinnerAndLoser_PersistsAcrossCalls()
    {
        var store = new InMemoryDuelRatingStore();
        await store.EnsureAsync("p_a", "Alice");
        await store.EnsureAsync("p_b", "Bob");

        var first = await store.RecordResultAsync("p_a", "AliceFirst", "p_b", string.Empty, DuelService.WinnerRatingDelta);

        Assert.Equal(new DuelRatingRecord("p_a", "AliceFirst", 1025, 1, 0), first.Winner);
        Assert.Equal(new DuelRatingRecord("p_b", "Bob", 1000, 0, 1), first.Loser);
        Assert.Equal(first.Winner, await store.GetAsync("p_a"));
        Assert.Equal(first.Loser, await store.GetAsync("p_b"));

        // Loser of the first duel wins a rematch; both ratings and win/loss counters accumulate.
        var rematch = await store.RecordResultAsync("p_b", "Bob", "p_a", "Alice", DuelService.WinnerRatingDelta);

        Assert.Equal(new DuelRatingRecord("p_b", "Bob", 1025, 1, 1), rematch.Winner);
        Assert.Equal(new DuelRatingRecord("p_a", "Alice", 1025, 1, 1), rematch.Loser);
        Assert.Equal(rematch.Winner, await store.GetAsync("p_b"));
        Assert.Equal(rematch.Loser, await store.GetAsync("p_a"));
    }

    [Fact]
    public async Task RecordResultAsync_CreatesMissingProfilesWithDefaultRating()
    {
        var store = new InMemoryDuelRatingStore();

        var (winner, loser) = await store.RecordResultAsync("p_w", "Winner", "p_l", "Loser", 40);

        Assert.Equal(new DuelRatingRecord("p_w", "Winner", 1040, 1, 0), winner);
        Assert.Equal(new DuelRatingRecord("p_l", "Loser", 1000, 0, 1), loser);
        Assert.Equal(2, (await store.GetAllAsync()).Count);
    }

    [Fact]
    public async Task AddRatingAsync_CreatesDefaultRatingThenAddsDelta()
    {
        var store = new InMemoryDuelRatingStore();

        var added = await store.AddRatingAsync("p_a", "Alice", DuelService.MobKillRatingDelta);

        Assert.Equal(new DuelRatingRecord("p_a", "Alice", DuelService.DefaultRating + DuelService.MobKillRatingDelta, 0, 0), added);
        Assert.Equal(added, await store.GetAsync("p_a"));

        var second = await store.AddRatingAsync("p_a", string.Empty, DuelService.BossKillRatingDelta);

        Assert.Equal(
            new DuelRatingRecord("p_a", "Alice", DuelService.DefaultRating + DuelService.MobKillRatingDelta + DuelService.BossKillRatingDelta, 0, 0),
            second);
        Assert.Equal(second, await store.GetAsync("p_a"));
    }

    [Fact]
    public async Task AddRatingAsync_UpdatesDisplayName_AndDoesNotChangeWinsOrLosses()
    {
        var store = new InMemoryDuelRatingStore();
        await store.RecordResultAsync("p_a", "Alice", "p_b", "Bob", DuelService.WinnerRatingDelta);

        var winner = await store.AddRatingAsync("p_a", "AliceRenamed", DuelService.BossKillRatingDelta);
        var loser = await store.AddRatingAsync("p_b", string.Empty, DuelService.BossKillRatingDelta);

        Assert.Equal(new DuelRatingRecord("p_a", "AliceRenamed", 1025 + DuelService.BossKillRatingDelta, 1, 0), winner);
        Assert.Equal(new DuelRatingRecord("p_b", "Bob", DuelService.DefaultRating + DuelService.BossKillRatingDelta, 0, 1), loser);
        Assert.Equal(winner, await store.GetAsync("p_a"));
        Assert.Equal(loser, await store.GetAsync("p_b"));
    }

    [Fact]
    public async Task GetAllAsync_ReturnsSnapshotsDetachedFromSubsequentMutations()
    {
        var store = new InMemoryDuelRatingStore();
        await store.EnsureAsync("p_a", "Alice");
        await store.EnsureAsync("p_b", "Bob");

        var snapshot = await store.GetAllAsync();
        Assert.Equal(2, snapshot.Count);

        await store.RecordResultAsync("p_a", "Alice", "p_b", "Bob", DuelService.WinnerRatingDelta);
        await store.EnsureAsync("p_c", "Carol");

        Assert.All(snapshot, record =>
        {
            Assert.Equal(DuelService.DefaultRating, record.Rating);
            Assert.Equal(0, record.Wins);
            Assert.Equal(0, record.Losses);
        });

        var current = await store.GetAllAsync();
        Assert.Equal(3, current.Count);
        Assert.Contains(current, r => r.PlayerId == "p_a" && r.Rating == 1025 && r.Wins == 1);
        Assert.Contains(current, r => r.PlayerId == "p_b" && r.Rating == 1000 && r.Losses == 1);
        Assert.Contains(current, r => r.PlayerId == "p_c" && r.DisplayName == "Carol");
    }
}
