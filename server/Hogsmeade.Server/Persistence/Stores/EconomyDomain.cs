using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Entities;

namespace Hogsmeade.Server.Persistence.Stores;

internal sealed record EconomySnapshot(
    WalletDto Wallet,
    LedgerEntry? ExistingEntry,
    int CurrentInventoryQuantity,
    ManaEconomySnapshot? Mana = null);

internal sealed record ManaEconomySnapshot(
    double CurrentMana,
    DateTimeOffset UpdatedAtUtc,
    double MaxMana,
    double RegenerationPercentPerMinute);

internal sealed record ManaMutation(double CurrentMana, DateTimeOffset UpdatedAtUtc);

internal sealed record EconomyDecision<T>(
    T Result,
    WalletDto? UpdatedWallet,
    int InventoryDelta,
    LedgerEntry? NewLedgerEntry,
    ManaMutation? Mana = null)
{
    public bool Mutates => NewLedgerEntry is not null;
}

internal static class EconomyDomain
{
    public const string PurchaseReason = "purchase";
    public const string RedeemReason = "redeem";
    public const string ConsumeReason = "consume";
    public const string GrantReason = "grant";
    public const string DevGrantReason = "dev_grant";
    public const string PaymentReason = "payment";
    public const string PaymentRefundReason = "payment_refund";
    public const string WelcomeBonusReason = "welcome_bonus";
    public const string WelcomeBonusIdempotencyKey = "welcome_bonus";
    public const long WelcomeBonusGalleons = 25;

    public static bool IsWelcomeBonusEligible(string? accountProvider) =>
        !string.IsNullOrWhiteSpace(accountProvider)
        && !string.Equals(accountProvider, "dev", StringComparison.OrdinalIgnoreCase);

    public static LedgerEntry CreateWelcomeBonusLedgerEntry(
        Guid playerId,
        WalletDto updatedWallet,
        DateTimeOffset now) =>
        new()
        {
            Id = Guid.NewGuid(),
            PlayerId = playerId,
            IdempotencyKey = WelcomeBonusIdempotencyKey,
            GalleonsDelta = WelcomeBonusGalleons,
            TicketsDelta = 0,
            Reason = WelcomeBonusReason,
            ReferenceId = LedgerReceipt.EncodeGrant(updatedWallet.Galleons, updatedWallet.Tickets, updatedWallet.Version),
            CreatedAtUtc = now,
        };

    public static EconomyDecision<PurchaseResultDto> DecidePurchase(
        Guid playerId,
        ShopItemDto item,
        uint quantity,
        string idempotencyKey,
        EconomySnapshot snapshot,
        DateTimeOffset now)
    {
        if (snapshot.ExistingEntry is { } existing)
        {
            if ((existing.Reason == PurchaseReason)
                && LedgerReceipt.TryDecodePurchase(existing.ReferenceId, out var receipt)
                && receipt.ItemId == item.ItemId
                && receipt.Quantity == quantity)
            {
                return new EconomyDecision<PurchaseResultDto>(
                    new PurchaseResultDto(
                        true,
                        ErrorCode.Unspecified,
                        item.ItemId,
                        quantity,
                        receipt.ToWallet(playerId, existing.CreatedAtUtc),
                        existing.Id,
                        IsReplay: true),
                    null,
                    0,
                    null);
            }

            return new EconomyDecision<PurchaseResultDto>(
                new PurchaseResultDto(
                    false,
                    ErrorCode.IdempotencyConflict,
                    item.ItemId,
                    quantity,
                    snapshot.Wallet,
                    existing.Id,
                    "Ключ идемпотентности уже использован с другим запросом.",
                    IsReplay: false),
                null,
                0,
                null);
        }

        if (item.Kind is ShopItemKind.Wand or ShopItemKind.Spell)
        {
            if (quantity != 1)
            {
                return Failure(ErrorCode.InvalidPayload, "Палочки и заклинания приобретаются по одному.");
            }

            if (snapshot.CurrentInventoryQuantity > 0)
            {
                return Failure(ErrorCode.Conflict, item.Kind == ShopItemKind.Spell
                    ? "Это заклинание уже выучено."
                    : "Эта палочка уже есть в инвентаре.");
            }
        }

        if (item.PriceTickets is > 0 || item.PriceGalleons <= 0)
        {
            return Failure(ErrorCode.InvalidPayload, "Товар нельзя купить за галлеоны.");
        }

        long totalPrice;
        try
        {
            totalPrice = checked(item.PriceGalleons * quantity);
        }
        catch (OverflowException)
        {
            return Failure(ErrorCode.InvalidPayload, "Итоговая стоимость покупки превышает допустимый диапазон.");
        }

        if (totalPrice <= 0)
        {
            return Failure(ErrorCode.InvalidPayload, "Некорректная цена товара.");
        }

        if (snapshot.Wallet.Galleons < totalPrice)
        {
            return Failure(ErrorCode.InsufficientFunds, "Недостаточно галлеонов.");
        }

        WalletDto updated;
        try
        {
            updated = snapshot.Wallet with
            {
                Galleons = checked(snapshot.Wallet.Galleons - totalPrice),
                Version = checked(snapshot.Wallet.Version + 1),
                UpdatedAtUtc = now,
            };
        }
        catch (OverflowException)
        {
            return Failure(ErrorCode.Conflict, "Переполнение версии кошелька.");
        }

        var entry = new LedgerEntry
        {
            Id = Guid.NewGuid(),
            PlayerId = playerId,
            IdempotencyKey = idempotencyKey,
            GalleonsDelta = -totalPrice,
            TicketsDelta = 0,
            Reason = PurchaseReason,
            ReferenceId = LedgerReceipt.EncodePurchase(
                item.ItemId,
                quantity,
                updated.Galleons,
                updated.Tickets,
                updated.Version,
                ErrorCode.Unspecified),
            CreatedAtUtc = now,
        };

        return new EconomyDecision<PurchaseResultDto>(
            new PurchaseResultDto(true, ErrorCode.Unspecified, item.ItemId, quantity, updated, entry.Id),
            updated,
            checked((int)quantity),
            entry);

        EconomyDecision<PurchaseResultDto> Failure(ErrorCode code, string message) =>
            new(new PurchaseResultDto(false, code, item.ItemId, quantity, snapshot.Wallet, null, message), null, 0, null);
    }

    public static EconomyDecision<RedeemResultDto> DecideRedeem(
        Guid playerId,
        ShopItemDto item,
        string idempotencyKey,
        EconomySnapshot snapshot,
        DateTimeOffset now)
    {
        if (snapshot.ExistingEntry is { } existing)
        {
            if (existing.Reason == RedeemReason
                && existing.GalleonsDelta == 0
                && existing.TicketsDelta < 0
                && LedgerReceipt.TryDecodePurchase(existing.ReferenceId, out var receipt)
                && receipt.ItemId == item.ItemId
                && receipt.Quantity == 1)
            {
                return new EconomyDecision<RedeemResultDto>(
                    new RedeemResultDto(
                        true,
                        ErrorCode.Unspecified,
                        item.ItemId,
                        -existing.TicketsDelta,
                        receipt.ToWallet(playerId, existing.CreatedAtUtc),
                        existing.Id,
                        IsReplay: true),
                    null,
                    0,
                    null);
            }

            return Failure(ErrorCode.IdempotencyConflict, "Ключ идемпотентности уже использован с другим запросом.", existing.Id);
        }

        if (item.Kind != ShopItemKind.Cosmetic || item.PriceTickets is not > 0)
        {
            return Failure(ErrorCode.InvalidPayload, "Товар нельзя приобрести за билеты.");
        }

        var price = item.PriceTickets.Value;
        if (snapshot.Wallet.Tickets < price)
        {
            return Failure(ErrorCode.InsufficientFunds, "Недостаточно билетов.");
        }

        WalletDto updated;
        try
        {
            updated = snapshot.Wallet with
            {
                Tickets = checked(snapshot.Wallet.Tickets - price),
                Version = checked(snapshot.Wallet.Version + 1),
                UpdatedAtUtc = now,
            };
        }
        catch (OverflowException)
        {
            return Failure(ErrorCode.Conflict, "Переполнение версии кошелька.");
        }

        var entry = new LedgerEntry
        {
            Id = Guid.NewGuid(),
            PlayerId = playerId,
            IdempotencyKey = idempotencyKey,
            GalleonsDelta = 0,
            TicketsDelta = -price,
            Reason = RedeemReason,
            ReferenceId = LedgerReceipt.EncodePurchase(
                item.ItemId,
                1,
                updated.Galleons,
                updated.Tickets,
                updated.Version,
                ErrorCode.Unspecified),
            CreatedAtUtc = now,
        };

        return new EconomyDecision<RedeemResultDto>(
            new RedeemResultDto(true, ErrorCode.Unspecified, item.ItemId, price, updated, entry.Id),
            updated,
            1,
            entry);

        EconomyDecision<RedeemResultDto> Failure(ErrorCode code, string message, Guid? existingId = null) =>
            new(new RedeemResultDto(false, code, item.ItemId, 0, snapshot.Wallet, existingId, message), null, 0, null);
    }

    public static EconomyDecision<ConsumeResultDto> DecideConsume(
        Guid playerId,
        ShopItemDto item,
        uint quantity,
        string idempotencyKey,
        EconomySnapshot snapshot,
        DateTimeOffset now)
    {
        if (snapshot.ExistingEntry is { } existing)
        {
            if (existing.Reason == ConsumeReason
                && LedgerReceipt.TryDecodeConsume(existing.ReferenceId, out var receipt)
                && receipt.ItemId == item.ItemId
                && receipt.Quantity == quantity)
            {
                return new EconomyDecision<ConsumeResultDto>(
                    new ConsumeResultDto(
                        true,
                        ErrorCode.Unspecified,
                        item.ItemId,
                        quantity,
                        receipt.Remaining,
                        item.ConsumeEffect,
                        receipt.ToWallet(playerId, existing.CreatedAtUtc),
                        existing.Id,
                        Mana: null,
                        ManaRestored: receipt.ManaRestored ?? 0,
                        IsReplay: true),
                    null,
                    0,
                    null);
            }

            return new EconomyDecision<ConsumeResultDto>(
                new ConsumeResultDto(
                    false,
                    ErrorCode.IdempotencyConflict,
                    item.ItemId,
                    quantity,
                    snapshot.CurrentInventoryQuantity,
                    null,
                    snapshot.Wallet,
                    existing.Id,
                    "Ключ идемпотентности уже использован с другим запросом.",
                    IsReplay: false),
                null,
                0,
                null);
        }

        if (item.Kind != ShopItemKind.Consumable || item.ConsumeEffect is null)
        {
            return Failure(ErrorCode.InvalidPayload, "Товар нельзя использовать.");
        }

        if (quantity == 0 || quantity > checked((uint)int.MaxValue) || snapshot.CurrentInventoryQuantity < (long)quantity)
        {
            return Failure(ErrorCode.Conflict, "Недостаточно товара в инвентаре.");
        }

        var remaining = snapshot.CurrentInventoryQuantity - (int)quantity;
        double? manaCurrent = null;
        double? manaMax = null;
        double? manaRestored = null;
        ManaStateDto? manaState = null;
        ManaMutation? manaMutation = null;
        if (snapshot.Mana is { } mana && item.ConsumeEffect.ManaRestorePercent > 0)
        {
            var regenerated = ManaDomain.ApplyRegeneration(
                mana.CurrentMana,
                mana.MaxMana,
                mana.UpdatedAtUtc,
                now,
                mana.RegenerationPercentPerMinute);
            var restored = regenerated + mana.MaxMana * item.ConsumeEffect.ManaRestorePercent / 100.0 * quantity;
            var maxAfterConsumption = mana.MaxMana;
            var updated = Math.Min(maxAfterConsumption, restored);
            var restoredAmount = Math.Max(0, updated - regenerated);
            manaCurrent = updated;
            manaMax = maxAfterConsumption;
            manaRestored = restoredAmount;
            manaState = new ManaStateDto(updated, maxAfterConsumption, mana.RegenerationPercentPerMinute);
            manaMutation = new ManaMutation(updated, now);
        }

        string referenceId;
        try
        {
            referenceId = LedgerReceipt.EncodeConsume(
                item.ItemId,
                quantity,
                remaining,
                snapshot.Wallet.Galleons,
                snapshot.Wallet.Tickets,
                snapshot.Wallet.Version,
                manaCurrent,
                manaMax,
                manaRestored);
        }
        catch (InvalidOperationException)
        {
            return Failure(ErrorCode.Conflict, "Не удалось сохранить операцию использования. Попробуйте ещё раз.");
        }

        var entry = new LedgerEntry
        {
            Id = Guid.NewGuid(),
            PlayerId = playerId,
            IdempotencyKey = idempotencyKey,
            GalleonsDelta = 0,
            TicketsDelta = 0,
            Reason = ConsumeReason,
            ReferenceId = referenceId,
            CreatedAtUtc = now,
        };

        return new EconomyDecision<ConsumeResultDto>(
            new ConsumeResultDto(
                true,
                ErrorCode.Unspecified,
                item.ItemId,
                quantity,
                remaining,
                item.ConsumeEffect,
                snapshot.Wallet,
                entry.Id,
                Mana: manaState,
                ManaRestored: manaRestored ?? 0),
            null,
            -(int)quantity,
            entry,
            manaMutation);

        EconomyDecision<ConsumeResultDto> Failure(ErrorCode code, string message) =>
            new(new ConsumeResultDto(
                false,
                code,
                item.ItemId,
                quantity,
                snapshot.CurrentInventoryQuantity,
                null,
                snapshot.Wallet,
                null,
                message), null, 0, null);
    }

    public static EconomyDecision<SpendResultDto> DecideSpend(
        Guid playerId,
        SpendRequestDto request,
        EconomySnapshot snapshot,
        DateTimeOffset now)
    {
        if (request.AmountGalleons <= 0)
        {
            return Failure(ErrorCode.InvalidPayload, "Сумма списания должна быть положительной.");
        }

        if (snapshot.ExistingEntry is { } existing)
        {
            if (existing.Reason == request.Reason
                && existing.GalleonsDelta < 0
                && existing.TicketsDelta == 0
                && LedgerReceipt.TryDecodeSpend(existing.ReferenceId, out var receipt)
                && -existing.GalleonsDelta == request.AmountGalleons
                && receipt.CallerReferenceId == (request.ReferenceId ?? string.Empty))
            {
                return new EconomyDecision<SpendResultDto>(
                    new SpendResultDto(
                        true,
                        ErrorCode.Unspecified,
                        request.AmountGalleons,
                        receipt.ToWallet(playerId, existing.CreatedAtUtc),
                        existing.Id,
                        IsReplay: true),
                    null,
                    0,
                    null);
            }

            return Failure(ErrorCode.IdempotencyConflict, "Ключ идемпотентности уже использован с другим запросом.", existing.Id);
        }

        if (snapshot.Wallet.Galleons < request.AmountGalleons)
        {
            return Failure(ErrorCode.InsufficientFunds, "Недостаточно галлеонов.");
        }

        WalletDto updated;
        try
        {
            updated = snapshot.Wallet with
            {
                Galleons = checked(snapshot.Wallet.Galleons - request.AmountGalleons),
                Version = checked(snapshot.Wallet.Version + 1),
                UpdatedAtUtc = now,
            };
        }
        catch (OverflowException)
        {
            return Failure(ErrorCode.Conflict, "Переполнение версии кошелька.");
        }

        var entry = new LedgerEntry
        {
            Id = Guid.NewGuid(),
            PlayerId = playerId,
            IdempotencyKey = request.IdempotencyKey,
            GalleonsDelta = -request.AmountGalleons,
            TicketsDelta = 0,
            Reason = request.Reason,
            ReferenceId = LedgerReceipt.EncodeSpend(updated.Galleons, updated.Tickets, updated.Version, request.ReferenceId),
            CreatedAtUtc = now,
        };

        return new EconomyDecision<SpendResultDto>(
            new SpendResultDto(true, ErrorCode.Unspecified, request.AmountGalleons, updated, entry.Id),
            updated,
            0,
            entry);

        EconomyDecision<SpendResultDto> Failure(ErrorCode code, string message, Guid? existingId = null) =>
            new(new SpendResultDto(false, code, 0, snapshot.Wallet, existingId, message), null, 0, null);
    }

    public static EconomyDecision<AwardTicketsResultDto> DecideAwardTickets(
        Guid playerId,
        AwardTicketsRequestDto request,
        EconomySnapshot snapshot,
        DateTimeOffset now)
    {
        if (snapshot.ExistingEntry is { } existing)
        {
            if (LedgerReceipt.TryDecodeTickets(existing.ReferenceId, out var receipt)
                && existing.Reason == request.Reason
                && existing.TicketsDelta == request.Amount
                && existing.GalleonsDelta == 0
                && receipt.CallerReferenceId == (request.ReferenceId ?? string.Empty))
            {
                return new EconomyDecision<AwardTicketsResultDto>(
                    new AwardTicketsResultDto(
                        true,
                        ErrorCode.Unspecified,
                        request.Amount,
                        receipt.ToWallet(playerId, existing.CreatedAtUtc),
                        existing.Id,
                        IsReplay: true),
                    null,
                    0,
                    null);
            }

            return Conflict();
        }

        WalletDto updated;
        try
        {
            updated = snapshot.Wallet with
            {
                Tickets = checked(snapshot.Wallet.Tickets + request.Amount),
                Version = checked(snapshot.Wallet.Version + 1),
                UpdatedAtUtc = now,
            };
        }
        catch (OverflowException)
        {
            return Failure(ErrorCode.Conflict, "Переполнение баланса билетов или версии кошелька.");
        }

        var entry = new LedgerEntry
        {
            Id = Guid.NewGuid(),
            PlayerId = playerId,
            IdempotencyKey = request.IdempotencyKey,
            GalleonsDelta = 0,
            TicketsDelta = request.Amount,
            Reason = request.Reason,
            ReferenceId = LedgerReceipt.EncodeTickets(updated.Galleons, updated.Tickets, updated.Version, request.ReferenceId),
            CreatedAtUtc = now,
        };

        return new EconomyDecision<AwardTicketsResultDto>(
            new AwardTicketsResultDto(true, ErrorCode.Unspecified, request.Amount, updated, entry.Id),
            updated,
            0,
            entry);

        EconomyDecision<AwardTicketsResultDto> Conflict() =>
            Failure(ErrorCode.IdempotencyConflict, "Ключ идемпотентности уже использован с другим запросом.", existingId: snapshot.ExistingEntry?.Id);

        EconomyDecision<AwardTicketsResultDto> Failure(ErrorCode code, string message, Guid? existingId = null) =>
            new(new AwardTicketsResultDto(false, code, 0, snapshot.Wallet, existingId, message), null, 0, null);
    }

    public static EconomyDecision<AwardTicketsResultDto> DecideGrant(
        Guid playerId,
        GrantRequestDto request,
        EconomySnapshot snapshot,
        DateTimeOffset now)
    {
        if (snapshot.ExistingEntry is { } existing)
        {
            if (LedgerReceipt.TryDecodeGrant(existing.ReferenceId, out var receipt)
                && existing.Reason == request.Reason
                && existing.GalleonsDelta == request.Galleons
                && existing.TicketsDelta == request.Tickets)
            {
                return new EconomyDecision<AwardTicketsResultDto>(
                    new AwardTicketsResultDto(
                        true,
                        ErrorCode.Unspecified,
                        request.Tickets,
                        receipt.ToWallet(playerId, existing.CreatedAtUtc),
                        existing.Id,
                        IsReplay: true),
                    null,
                    0,
                    null);
            }

            return new EconomyDecision<AwardTicketsResultDto>(
                new AwardTicketsResultDto(
                    false,
                    ErrorCode.IdempotencyConflict,
                    0,
                    snapshot.Wallet,
                    existing.Id,
                    "Ключ идемпотентности уже использован с другим запросом.",
                    IsReplay: false),
                null,
                0,
                null);
        }

        WalletDto updated;
        try
        {
            updated = snapshot.Wallet with
            {
                Galleons = checked(snapshot.Wallet.Galleons + request.Galleons),
                Tickets = checked(snapshot.Wallet.Tickets + request.Tickets),
                Version = checked(snapshot.Wallet.Version + 1),
                UpdatedAtUtc = now,
            };
        }
        catch (OverflowException)
        {
            return new EconomyDecision<AwardTicketsResultDto>(
                new AwardTicketsResultDto(false, ErrorCode.Conflict, 0, snapshot.Wallet, null, "Переполнение баланса кошелька или его версии."),
                null,
                0,
                null);
        }

        var entry = new LedgerEntry
        {
            Id = Guid.NewGuid(),
            PlayerId = playerId,
            IdempotencyKey = request.IdempotencyKey,
            GalleonsDelta = request.Galleons,
            TicketsDelta = request.Tickets,
            Reason = request.Reason,
            ReferenceId = LedgerReceipt.EncodeGrant(updated.Galleons, updated.Tickets, updated.Version),
            CreatedAtUtc = now,
        };

        return new EconomyDecision<AwardTicketsResultDto>(
            new AwardTicketsResultDto(true, ErrorCode.Unspecified, request.Tickets, updated, entry.Id),
            updated,
            0,
            entry);
    }

    public static LedgerEntry CreatePaymentLedgerEntry(
        Guid orderId,
        Guid playerId,
        long galleonsAmount,
        WalletDto updatedWallet,
        DateTimeOffset now) =>
        new()
        {
            Id = Guid.NewGuid(),
            PlayerId = playerId,
            IdempotencyKey = GetPaymentLedgerKey(orderId),
            GalleonsDelta = galleonsAmount,
            TicketsDelta = 0,
            Reason = PaymentReason,
            ReferenceId = LedgerReceipt.EncodePayment(orderId, updatedWallet.Galleons, updatedWallet.Tickets, updatedWallet.Version),
            CreatedAtUtc = now,
        };

    public static string GetPaymentLedgerKey(Guid orderId) => $"payment:{orderId:D}";

    public static LedgerEntry CreatePaymentRefundLedgerEntry(
        Guid orderId,
        Guid playerId,
        long recoveredGalleons,
        WalletDto updatedWallet,
        DateTimeOffset now) =>
        new()
        {
            Id = Guid.NewGuid(),
            PlayerId = playerId,
            IdempotencyKey = GetPaymentRefundLedgerKey(orderId),
            GalleonsDelta = -recoveredGalleons,
            TicketsDelta = 0,
            Reason = PaymentRefundReason,
            ReferenceId = LedgerReceipt.EncodePayment(orderId, updatedWallet.Galleons, updatedWallet.Tickets, updatedWallet.Version),
            CreatedAtUtc = now,
        };

    public static string GetPaymentRefundLedgerKey(Guid orderId) => $"payment_refund:{orderId:D}";
}
