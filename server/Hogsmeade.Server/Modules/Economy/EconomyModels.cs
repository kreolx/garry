using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.Economy;

public sealed record WalletDto(
    Guid PlayerId,
    long Galleons,
    long Tickets,
    long Version,
    DateTimeOffset UpdatedAtUtc,
    ulong UpdatedServerTick = 0);

public sealed record ManaStateDto(
    double CurrentMana,
    double MaxMana,
    double RegenerationPercentPerMinute);

public sealed record ManaSpendResultDto(
    bool Success,
    ErrorCode ErrorCode,
    ManaStateDto Mana,
    string? Message = null);

public sealed record ConsumeEffectDto(
    string EffectKey,
    string DisplayText,
    uint DurationSeconds,
    bool CosmeticOnly = true,
    int ManaRestorePercent = 0);

public sealed record ShopItemDto(
    string ItemId,
    string Title,
    string Description,
    ShopItemKind Kind,
    long PriceGalleons,
    string IconKey,
    string MetadataJson = "{}",
    ConsumeEffectDto? ConsumeEffect = null,
    long? PriceTickets = null,
    int MaxManaBonus = 0);

public sealed record RedeemRequestDto(
    string ItemId,
    string IdempotencyKey);

public sealed record RedeemResultDto(
    bool Success,
    ErrorCode ErrorCode,
    string ItemId,
    long TicketsSpent,
    WalletDto Wallet,
    Guid? LedgerEntryId,
    string? Message = null,
    bool IsReplay = false);

public sealed record ShopCatalogDto(
    ulong CatalogVersion,
    IReadOnlyList<ShopItemDto> Items);

public sealed record PurchaseRequestDto(
    string ItemId,
    uint Quantity,
    string IdempotencyKey);

public sealed record PurchaseResultDto(
    bool Success,
    ErrorCode ErrorCode,
    string ItemId,
    uint Quantity,
    WalletDto Wallet,
    Guid? LedgerEntryId,
    string? Message = null,
    bool IsReplay = false);

public sealed record ConsumeRequestDto(
    string ItemId,
    string IdempotencyKey,
    uint Quantity = 1);

public sealed record ConsumeResultDto(
    bool Success,
    ErrorCode ErrorCode,
    string ItemId,
    uint Quantity,
    int RemainingQuantity,
    ConsumeEffectDto? Effect,
    WalletDto Wallet,
    Guid? LedgerEntryId,
    string? Message = null,
    bool IsReplay = false,
    ManaStateDto? Mana = null,
    double ManaRestored = 0);

public sealed record SpendRequestDto(
    long AmountGalleons,
    string Reason,
    string IdempotencyKey,
    string? ReferenceId = null);

public sealed record SpendResultDto(
    bool Success,
    ErrorCode ErrorCode,
    long GalleonsSpent,
    WalletDto Wallet,
    Guid? LedgerEntryId,
    string? Message = null,
    bool IsReplay = false);

public sealed record AwardTicketsRequestDto(
    long Amount,
    string Reason,
    string IdempotencyKey,
    string? ReferenceId = null);

public sealed record AwardTicketsResultDto(
    bool Success,
    ErrorCode ErrorCode,
    long TicketsAwarded,
    WalletDto Wallet,
    Guid? LedgerEntryId,
    string? Message = null,
    bool IsReplay = false);

public sealed record GrantRequestDto(
    long Galleons,
    long Tickets,
    string Reason,
    string IdempotencyKey);

public sealed record InventoryItemDto(
    Guid Id,
    string ItemId,
    int Quantity,
    DateTimeOffset AcquiredAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record LedgerEntryDto(
    Guid Id,
    long GalleonsDelta,
    long TicketsDelta,
    string Reason,
    string? ItemId,
    string? ReferenceId,
    DateTimeOffset CreatedAtUtc);

public sealed record LedgerOperationDto(
    Guid Id,
    string IdempotencyKey,
    long GalleonsDelta,
    long TicketsDelta,
    string Reason,
    string? ReferenceId,
    DateTimeOffset CreatedAtUtc);
