using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Stores;
using Xunit;

namespace Hogsmeade.Tests.MiniGames;

public sealed class EntryRecoveryTests
{
    [Fact]
    public async Task GetLedgerEntryByKey_FindsRefundedEntryBeyondRecentLedgerWindow()
    {
        var database = new InMemoryEconomyDatabase();
        IEconomyService economy = new EconomyService(new InMemoryEconomyStore(database), new ServerShopCatalog());
        var playerId = Guid.NewGuid();

        await economy.GrantAsync(playerId, new GrantRequestDto(1000, 0, "dev_grant", "seed"));
        var spend = await economy.SpendAsync(playerId, new SpendRequestDto(5, "minigame_entry", "mg-entry:Gobstones:old", "Gobstones"));
        Assert.True(spend.Success);
        var refund = await economy.GrantAsync(playerId, new GrantRequestDto(5, 0, "minigame_entry_refund", "refund:mg-entry:Gobstones:old"));
        Assert.True(refund.Success);

        for (var i = 0; i < 250; i++)
        {
            await economy.GrantAsync(playerId, new GrantRequestDto(1, 0, "dev_grant", $"noise-{i}"));
        }

        var recent = await economy.GetLedgerAsync(playerId, 200);
        Assert.Equal(200, recent.Count);
        Assert.DoesNotContain(recent, e => e.Reason == "minigame_entry_refund");

        var persistedRefund = await economy.GetLedgerEntryByKeyAsync(playerId, "refund:mg-entry:Gobstones:old");
        Assert.NotNull(persistedRefund);
        Assert.Equal(5L, persistedRefund!.GalleonsDelta);
        Assert.Equal("minigame_entry_refund", persistedRefund.Reason);

        var persistedSpend = await economy.GetLedgerEntryByKeyAsync(playerId, "mg-entry:Gobstones:old");
        Assert.NotNull(persistedSpend);
        Assert.Equal(-5L, persistedSpend!.GalleonsDelta);
        Assert.Null(await economy.GetLedgerEntryByKeyAsync(playerId, "refund:mg-entry:Gobstones:missing"));
    }

    [Fact]
    public async Task CompensationRefund_IsIdempotentUnderConcurrentRetries()
    {
        var database = new InMemoryEconomyDatabase();
        IEconomyService economy = new EconomyService(new InMemoryEconomyStore(database), new ServerShopCatalog());
        var playerId = Guid.NewGuid();

        await economy.GrantAsync(playerId, new GrantRequestDto(10, 0, "dev_grant", "seed"));
        var spend = await economy.SpendAsync(playerId, new SpendRequestDto(5, "minigame_entry", "mg-entry:Gobstones:dup", "Gobstones"));
        Assert.True(spend.Success);
        Assert.Equal(5L, spend.Wallet.Galleons);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            economy.GrantAsync(playerId, new GrantRequestDto(5, 0, "minigame_entry_refund", "refund:mg-entry:Gobstones:dup"))));

        Assert.All(results, r => Assert.True(r.Success));
        Assert.True(results.Count(r => !r.IsReplay) == 1, string.Join(", ", results.Select(r => $"{r.IsReplay}:{r.Wallet.Galleons}v{r.Wallet.Version}:{r.LedgerEntryId}")));
        var wallet = await economy.GetWalletAsync(playerId);
        Assert.True(wallet.Galleons == 10, $"Wallet={wallet.Galleons} v{wallet.Version}; results: {string.Join(", ", results.Select(r => $"{r.IsReplay}:{r.Wallet.Galleons}v{r.Wallet.Version}"))}");

        var replaySpend = await economy.SpendAsync(playerId, new SpendRequestDto(5, "minigame_entry", "mg-entry:Gobstones:dup", "Gobstones"));
        Assert.True(replaySpend.IsReplay);
        Assert.Equal(5L, replaySpend.Wallet.Galleons);
        Assert.Equal(10L, (await economy.GetWalletAsync(playerId)).Galleons);
        Assert.Equal(ErrorCode.Unspecified, replaySpend.ErrorCode);
    }
}
