using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;

namespace Hogsmeade.Tests.Economy;

public sealed class WelcomeBonusTests
{
    private static (EconomyService Service, InMemoryEconomyDatabase Db) CreateService()
    {
        var db = new InMemoryEconomyDatabase();
        var service = new EconomyService(new InMemoryEconomyStore(db), new ServerShopCatalog());
        return (service, db);
    }

    private static void SeedAccount(InMemoryEconomyDatabase db, Guid playerId, string provider)
    {
        var now = DateTimeOffset.UtcNow;
        db.Accounts[playerId] = new Account
        {
            Id = playerId,
            Provider = provider,
            ExternalId = "ext",
            DisplayName = "Test",
            CreatedAtUtc = now,
            LastLoginAtUtc = now,
        };
    }

    [Theory]
    [InlineData("yandex")]
    [InlineData("vkid")]
    [InlineData("vk_mini_app")]
    [InlineData("password")]
    [InlineData("phone")]
    public async Task RealProvider_FirstWalletCreation_GrantsOneTimeWelcomeBonus(string provider)
    {
        var (service, db) = CreateService();
        var playerId = Guid.NewGuid();
        SeedAccount(db, playerId, provider);

        var first = await service.GetWalletAsync(playerId);

        Assert.Equal(playerId, first.PlayerId);
        Assert.Equal(EconomyDomain.WelcomeBonusGalleons, first.Galleons);
        Assert.Equal(0L, first.Tickets);
        Assert.Equal(1L, first.Version);

        var ledger = await service.GetLedgerAsync(playerId);
        var entry = Assert.Single(ledger);
        Assert.Equal(EconomyDomain.WelcomeBonusReason, entry.Reason);
        Assert.Equal(EconomyDomain.WelcomeBonusGalleons, entry.GalleonsDelta);
        Assert.Equal(0L, entry.TicketsDelta);

        var second = await service.GetWalletAsync(playerId);
        var ensured = await service.EnsureWalletAsync(playerId);

        Assert.Equal(EconomyDomain.WelcomeBonusGalleons, second.Galleons);
        Assert.Equal(0L, second.Tickets);
        Assert.Equal(1L, second.Version);
        Assert.Equal(EconomyDomain.WelcomeBonusGalleons, ensured.Galleons);
        Assert.Equal(0L, ensured.Tickets);
        Assert.Equal(1L, ensured.Version);
        Assert.Single(await service.GetLedgerAsync(playerId));
    }

    [Fact]
    public async Task DevAccount_DoesNotReceiveWelcomeBonus()
    {
        var (service, db) = CreateService();
        var playerId = Guid.NewGuid();
        SeedAccount(db, playerId, "dev");

        var wallet = await service.GetWalletAsync(playerId);

        Assert.Equal(playerId, wallet.PlayerId);
        Assert.Equal(0L, wallet.Galleons);
        Assert.Equal(0L, wallet.Tickets);
        Assert.Equal(0L, wallet.Version);
        Assert.Empty(await service.GetLedgerAsync(playerId));
    }

    [Fact]
    public async Task MissingAccount_DefaultsToDevAndDoesNotReceiveWelcomeBonus()
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();

        var wallet = await service.GetWalletAsync(playerId);

        Assert.Equal(playerId, wallet.PlayerId);
        Assert.Equal(0L, wallet.Galleons);
        Assert.Equal(0L, wallet.Tickets);
        Assert.Equal(0L, wallet.Version);
        Assert.Empty(await service.GetLedgerAsync(playerId));
    }

    [Fact]
    public async Task DifferentAccounts_ReceiveSeparateBonuses()
    {
        var (service, db) = CreateService();
        var firstPlayerId = Guid.NewGuid();
        var secondPlayerId = Guid.NewGuid();
        SeedAccount(db, firstPlayerId, "yandex");
        SeedAccount(db, secondPlayerId, "vkid");

        var firstWallet = await service.GetWalletAsync(firstPlayerId);
        var secondWallet = await service.GetWalletAsync(secondPlayerId);

        Assert.Equal(EconomyDomain.WelcomeBonusGalleons, firstWallet.Galleons);
        Assert.Equal(0L, firstWallet.Tickets);
        Assert.Equal(1L, firstWallet.Version);
        Assert.Equal(EconomyDomain.WelcomeBonusGalleons, secondWallet.Galleons);
        Assert.Equal(0L, secondWallet.Tickets);
        Assert.Equal(1L, secondWallet.Version);

        var firstEntry = Assert.Single(await service.GetLedgerAsync(firstPlayerId));
        var secondEntry = Assert.Single(await service.GetLedgerAsync(secondPlayerId));

        Assert.Equal(EconomyDomain.WelcomeBonusReason, firstEntry.Reason);
        Assert.Equal(EconomyDomain.WelcomeBonusGalleons, firstEntry.GalleonsDelta);
        Assert.Equal(0L, firstEntry.TicketsDelta);
        Assert.Equal(EconomyDomain.WelcomeBonusReason, secondEntry.Reason);
        Assert.Equal(EconomyDomain.WelcomeBonusGalleons, secondEntry.GalleonsDelta);
        Assert.Equal(0L, secondEntry.TicketsDelta);
        Assert.NotEqual(firstEntry.Id, secondEntry.Id);
    }
}
