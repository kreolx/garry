using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.Economy;

public static class EconomyMapping
{
    public static WalletBalance ToProto(this WalletDto wallet, ulong? serverTick = null) => new()
    {
        Galleons = wallet.Galleons,
        Tickets = wallet.Tickets,
        Version = wallet.Version < 0 ? 0UL : (ulong)wallet.Version,
        UpdatedServerTick = serverTick ?? wallet.UpdatedServerTick,
    };

    public static ShopItem ToProto(this ShopItemDto item) => new()
    {
        ItemId = item.ItemId,
        Title = item.Title,
        Description = item.Description,
        Kind = item.Kind,
        PriceGalleons = item.PriceGalleons,
        IconKey = item.IconKey,
        MetadataJson = item.MetadataJson,
    };

    public static ShopCatalog ToProto(this ShopCatalogDto catalog) => new()
    {
        CatalogVersion = catalog.CatalogVersion,
        Items = { catalog.Items.Select(x => x.ToProto()) },
    };

    public static ManaState ToProto(this ManaStateDto mana) => new()
    {
        CurrentMana = mana.CurrentMana,
        MaxMana = mana.MaxMana,
        RegenerationPercentPerMinute = mana.RegenerationPercentPerMinute,
    };

    public static PurchaseResult ToProto(this PurchaseResultDto result, ulong? serverTick = null) => new()
    {
        Success = result.Success,
        ErrorCode = result.ErrorCode,
        ItemId = result.ItemId,
        Quantity = result.Quantity,
        Wallet = result.Wallet.ToProto(serverTick),
        LedgerEntryId = result.LedgerEntryId?.ToString("D") ?? string.Empty,
    };

    public static PurchaseRequestDto ToDto(this PurchaseRequest request) => new(
        request.ItemId,
        request.Quantity,
        request.IdempotencyKey);
}
