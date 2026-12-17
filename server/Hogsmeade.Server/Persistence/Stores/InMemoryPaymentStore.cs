using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Payments;
using Hogsmeade.Server.Modules.Payments.Providers;
using Hogsmeade.Server.Persistence.Entities;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed class InMemoryPaymentStore(InMemoryEconomyDatabase database) : IPaymentStore
{
    public async Task<PaymentOrderResultDto> CreatePendingOrderAsync(
        Guid playerId,
        PaymentPackageDto package,
        string provider,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var isVkVotes = string.Equals(provider, VkVotesPaymentProvider.ProviderName, StringComparison.Ordinal);
        var expectedVotes = isVkVotes ? package.VotesAmount : null;
        if (database.PaymentOrdersByKey.TryGetValue((playerId, idempotencyKey), out var existing))
        {
            if (existing.GalleonsAmount == package.GalleonsAmount
                && existing.AmountMinorUnits == package.AmountMinorUnits
                && string.Equals(existing.Currency, package.Currency, StringComparison.Ordinal)
                && existing.VotesAmount == expectedVotes
                && string.Equals(existing.Provider, provider, StringComparison.Ordinal))
            {
                return new PaymentOrderResultDto(true, PaymentErrorCode.None, PaymentDomain.ToDto(existing, package.PackageId, isReplay: true));
            }

            return new PaymentOrderResultDto(
                false,
                PaymentErrorCode.IdempotencyConflict,
                PaymentDomain.ToDto(existing, package.PackageId, isReplay: false),
                "Idempotency key was already used with a different payment request.");
        }

        var now = PostgresTransactionRunner.UtcNow();
        if (!database.Accounts.ContainsKey(playerId))
        {
            database.Accounts[playerId] = new Account
            {
                Id = playerId,
                Provider = "dev",
                ExternalId = playerId.ToString("D"),
                DisplayName = "DevWizard",
                CreatedAtUtc = now,
                LastLoginAtUtc = now,
            };
        }

        var order = new PaymentOrder
        {
            Id = Guid.NewGuid(),
            PlayerId = playerId,
            Provider = provider,
            IdempotencyKey = idempotencyKey,
            GalleonsAmount = package.GalleonsAmount,
            AmountMinorUnits = package.AmountMinorUnits,
            Currency = package.Currency,
            VotesAmount = expectedVotes,
            AppOrderId = isVkVotes ? database.NextAppOrderId() : null,
            Status = PaymentOrderStatus.Pending,
            CreatedAtUtc = now,
        };

        database.PaymentOrders[order.Id] = order;
        database.PaymentOrdersByKey[(playerId, idempotencyKey)] = order;
        return new PaymentOrderResultDto(true, PaymentErrorCode.None, PaymentDomain.ToDto(order, package.PackageId));
    }

    public async Task<PaymentOrderDto?> AttachProviderPaymentIdAsync(
        Guid orderId,
        string providerPaymentId,
        CancellationToken cancellationToken = default)
    {
        if (!database.PaymentOrders.TryGetValue(orderId, out var preview))
        {
            return null;
        }

        using var _ = await database.LockPlayerAsync(preview.PlayerId, cancellationToken);
        var order = database.PaymentOrders[orderId];
        if (order.Status == PaymentOrderStatus.Pending && order.ProviderPaymentId is null)
        {
            if (!database.IsProviderPaymentIdOwnedBy(providerPaymentId, orderId)
                && !database.TryReserveProviderPaymentId(providerPaymentId, orderId))
            {
                return null;
            }

            order.ProviderPaymentId = providerPaymentId;
        }

        return PaymentDomain.ToDto(order);
    }

    public async Task<PaymentOrderDto?> SetConfirmationUrlAsync(
        Guid orderId,
        string confirmationUrl,
        CancellationToken cancellationToken = default)
    {
        if (!database.PaymentOrders.TryGetValue(orderId, out var preview))
        {
            return null;
        }

        using var _ = await database.LockPlayerAsync(preview.PlayerId, cancellationToken);
        if (!database.PaymentOrders.TryGetValue(orderId, out var order)
            || order.Status != PaymentOrderStatus.Pending)
        {
            return null;
        }

        if (order.ConfirmationUrl is not null)
        {
            return string.Equals(order.ConfirmationUrl, confirmationUrl, StringComparison.Ordinal)
                ? PaymentDomain.ToDto(order)
                : null;
        }

        order.ConfirmationUrl = confirmationUrl;
        return PaymentDomain.ToDto(order);
    }

    public async Task<PaymentOrderDto?> PrepareVkVotesOrderAsync(
        Guid orderId,
        string externalItemId,
        string externalUserId,
        CancellationToken cancellationToken = default)
    {
        if (!database.PaymentOrders.TryGetValue(orderId, out var preview))
        {
            return null;
        }

        using var _ = await database.LockPlayerAsync(preview.PlayerId, cancellationToken);
        var order = database.PaymentOrders[orderId];
        if (!string.Equals(order.Provider, VkVotesPaymentProvider.ProviderName, StringComparison.Ordinal)
            || order.Status != PaymentOrderStatus.Pending)
        {
            return null;
        }

        if (order.ExternalItemId is not null)
        {
            return string.Equals(order.ExternalItemId, externalItemId, StringComparison.Ordinal)
                && string.Equals(order.ExternalUserId, externalUserId, StringComparison.Ordinal)
                ? PaymentDomain.ToDto(order)
                : null;
        }

        var conflict = database.PaymentOrders.Values.Any(x =>
            string.Equals(x.Provider, order.Provider, StringComparison.Ordinal)
            && string.Equals(x.ExternalItemId, externalItemId, StringComparison.Ordinal)
            && x.Id != orderId);
        if (conflict)
        {
            return null;
        }

        order.ExternalItemId = externalItemId;
        order.ExternalUserId = externalUserId;
        return PaymentDomain.ToDto(order);
    }

    public async Task<PaymentOrderDto?> GetOrderByExternalItemIdAsync(
        string provider,
        string externalItemId,
        CancellationToken cancellationToken = default)
    {
        var order = database.PaymentOrders.Values.FirstOrDefault(x =>
            string.Equals(x.Provider, provider, StringComparison.Ordinal)
            && string.Equals(x.ExternalItemId, externalItemId, StringComparison.Ordinal));
        if (order is null)
        {
            return null;
        }

        using var _ = await database.LockPlayerAsync(order.PlayerId, cancellationToken);
        return database.PaymentOrders.TryGetValue(order.Id, out var current) ? PaymentDomain.ToDto(current) : null;
    }

    public async Task<PaymentOrderDto?> BindVkVotesPlatformOrderAsync(
        Guid orderId,
        string providerPaymentId,
        string? providerItemId,
        bool isTestMode,
        CancellationToken cancellationToken = default)
    {
        if (!database.PaymentOrders.TryGetValue(orderId, out var preview))
        {
            return null;
        }

        using var _ = await database.LockPlayerAsync(preview.PlayerId, cancellationToken);
        var order = database.PaymentOrders[orderId];
        if (!string.Equals(order.Provider, VkVotesPaymentProvider.ProviderName, StringComparison.Ordinal)
            || order.Status is PaymentOrderStatus.Failed or PaymentOrderStatus.Cancelled)
        {
            return null;
        }

        if (order.IsTestMode is { } boundTestMode && boundTestMode != isTestMode)
        {
            return null;
        }

        if (order.ProviderPaymentId is { } attachedPaymentId
            && !string.Equals(attachedPaymentId, providerPaymentId, StringComparison.Ordinal))
        {
            return null;
        }

        if (providerItemId is not null
            && order.ProviderItemId is { } attachedItemId
            && !string.Equals(attachedItemId, providerItemId, StringComparison.Ordinal))
        {
            return null;
        }

        if (order.ProviderPaymentId is null)
        {
            if (!database.IsProviderPaymentIdOwnedBy(providerPaymentId, orderId)
                && !database.TryReserveProviderPaymentId(providerPaymentId, orderId))
            {
                return null;
            }

            order.ProviderPaymentId = providerPaymentId;
        }

        order.IsTestMode ??= isTestMode;
        if (providerItemId is not null)
        {
            order.ProviderItemId ??= providerItemId;
        }

        return PaymentDomain.ToDto(order);
    }

    public async Task<PaymentOrderDto?> GetOrderAsync(Guid playerId, Guid orderId, CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        return database.PaymentOrders.TryGetValue(orderId, out var order) && order.PlayerId == playerId
            ? PaymentDomain.ToDto(order)
            : null;
    }

    public async Task<PaymentOrderDto?> GetOrderByIdAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        if (!database.PaymentOrders.TryGetValue(orderId, out var preview))
        {
            return null;
        }

        using var _ = await database.LockPlayerAsync(preview.PlayerId, cancellationToken);
        return database.PaymentOrders.TryGetValue(orderId, out var order) ? PaymentDomain.ToDto(order) : null;
    }

    public Task<IReadOnlyList<PaymentOrderDto>> ListPendingOrdersAsync(
        string provider,
        DateTimeOffset olderThanUtc,
        int limit,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var clampedLimit = Math.Clamp(limit, 1, 500);
        PaymentOrder[] snapshot;
        try
        {
            snapshot = database.PaymentOrders.Values.ToArray();
        }
        catch (InvalidOperationException)
        {
            return Task.FromResult<IReadOnlyList<PaymentOrderDto>>([]);
        }

        IReadOnlyList<PaymentOrderDto> orders = snapshot
            .Where(x => string.Equals(x.Provider, provider, StringComparison.Ordinal)
                && x.Status == PaymentOrderStatus.Pending
                && !string.IsNullOrWhiteSpace(x.ProviderPaymentId)
                && x.CreatedAtUtc <= olderThanUtc)
            .OrderBy(x => x.CreatedAtUtc)
            .Take(clampedLimit)
            .Select(x => PaymentDomain.ToDto(x))
            .ToList();
        return Task.FromResult(orders);
    }

    public async Task<PaymentCallbackResultDto> CompleteOrderAsync(
        string provider,
        VerifiedPaymentCallback callback,
        CancellationToken cancellationToken = default)
    {
        if (!database.PaymentOrders.TryGetValue(callback.OrderId, out var preview))
        {
            return PaymentDomain.CallbackFailure(PaymentErrorCode.OrderNotFound, callback.OrderId, null, "Payment order was not found.");
        }

        using var _ = await database.LockPlayerAsync(preview.PlayerId, cancellationToken);
        var order = database.PaymentOrders[callback.OrderId];
        var validation = PaymentDomain.ValidateCallback(order, provider, callback);
        if (validation != PaymentErrorCode.None)
        {
            return PaymentDomain.CallbackFailure(validation, order.Id, order.Status, PaymentDomain.DescribeValidation(validation));
        }

        var ledgerKey = EconomyDomain.GetPaymentLedgerKey(order.Id);
        if (order.Status == PaymentOrderStatus.Completed)
        {
            var existingWallet = TryGetPaymentWallet(order, ledgerKey);
            return new PaymentCallbackResultDto(
                true,
                PaymentErrorCode.None,
                order.Id,
                order.Status,
                existingWallet,
                AlreadyProcessed: true);
        }

        if (!database.IsProviderPaymentIdOwnedBy(callback.ProviderPaymentId, order.Id)
            && !database.TryReserveProviderPaymentId(callback.ProviderPaymentId, order.Id))
        {
            return PaymentDomain.CallbackFailure(
                PaymentErrorCode.InvalidProviderPaymentId,
                order.Id,
                order.Status,
                "Provider payment id was already used for another order.");
        }

        var now = PostgresTransactionRunner.UtcNow();
        var wallet = database.Wallets.TryGetValue(order.PlayerId, out var existingWalletEntity)
            ? existingWalletEntity
            : InMemoryEconomyDatabase.CreateZeroWallet(order.PlayerId, now);

        if (!database.Wallets.ContainsKey(order.PlayerId))
        {
            database.Wallets[order.PlayerId] = wallet;
        }

        long newGalleons;
        long newVersion;
        try
        {
            newGalleons = checked(wallet.Galleons + order.GalleonsAmount);
            newVersion = checked(wallet.Version + 1);
        }
        catch (OverflowException)
        {
            return PaymentDomain.CallbackFailure(PaymentErrorCode.Overflow, order.Id, order.Status, "Wallet balance overflow.");
        }

        wallet.Galleons = newGalleons;
        wallet.Version = newVersion;
        wallet.UpdatedAtUtc = now;
        var walletDto = InMemoryEconomyDatabase.ToDto(wallet);

        order.Status = PaymentOrderStatus.Completed;
        order.ProviderPaymentId = callback.ProviderPaymentId;
        order.CompletedAtUtc = now;

        var entry = EconomyDomain.CreatePaymentLedgerEntry(order.Id, order.PlayerId, order.GalleonsAmount, walletDto, now);
        database.LedgerByKey[(order.PlayerId, ledgerKey)] = entry;
        database.LedgerEntries.Add(entry);

        return new PaymentCallbackResultDto(true, PaymentErrorCode.None, order.Id, order.Status, walletDto, AlreadyProcessed: false);
    }

    public async Task<PaymentCallbackResultDto> RefundOrderAsync(
        string provider,
        VerifiedPaymentCallback callback,
        CancellationToken cancellationToken = default)
    {
        if (!database.PaymentOrders.TryGetValue(callback.OrderId, out var preview))
        {
            return PaymentDomain.CallbackFailure(PaymentErrorCode.OrderNotFound, callback.OrderId, null, "Payment order was not found.");
        }

        using var _ = await database.LockPlayerAsync(preview.PlayerId, cancellationToken);
        var order = database.PaymentOrders[callback.OrderId];
        var validation = PaymentDomain.ValidateRefund(order, provider, callback);
        if (validation != PaymentErrorCode.None)
        {
            return PaymentDomain.CallbackFailure(validation, order.Id, order.Status, PaymentDomain.DescribeValidation(validation));
        }

        var refundKey = EconomyDomain.GetPaymentRefundLedgerKey(order.Id);
        if (order.Status == PaymentOrderStatus.Refunded)
        {
            var existingWallet = TryGetPaymentWallet(order, refundKey);
            return new PaymentCallbackResultDto(true, PaymentErrorCode.None, order.Id, order.Status, existingWallet, AlreadyProcessed: true);
        }

        var now = PostgresTransactionRunner.UtcNow();
        var wallet = database.Wallets.TryGetValue(order.PlayerId, out var existingWalletEntity)
            ? existingWalletEntity
            : InMemoryEconomyDatabase.CreateZeroWallet(order.PlayerId, now);
        if (!database.Wallets.ContainsKey(order.PlayerId))
        {
            database.Wallets[order.PlayerId] = wallet;
        }

        if (order.Status == PaymentOrderStatus.Pending)
        {
            order.Status = PaymentOrderStatus.Cancelled;
            order.RefundedAtUtc = now;
            return new PaymentCallbackResultDto(true, PaymentErrorCode.None, order.Id, order.Status, InMemoryEconomyDatabase.ToDto(wallet), AlreadyProcessed: false);
        }

        long recovered;
        long newVersion;
        try
        {
            recovered = Math.Min(wallet.Galleons, order.GalleonsAmount);
            newVersion = checked(wallet.Version + 1);
        }
        catch (OverflowException)
        {
            return PaymentDomain.CallbackFailure(PaymentErrorCode.Overflow, order.Id, order.Status, "Wallet version overflow.");
        }

        wallet.Galleons -= recovered;
        wallet.Version = newVersion;
        wallet.UpdatedAtUtc = now;
        var walletDto = InMemoryEconomyDatabase.ToDto(wallet);

        order.Status = PaymentOrderStatus.Refunded;
        order.RefundedAtUtc = now;

        var entry = EconomyDomain.CreatePaymentRefundLedgerEntry(order.Id, order.PlayerId, recovered, walletDto, now);
        database.LedgerByKey[(order.PlayerId, refundKey)] = entry;
        database.LedgerEntries.Add(entry);

        return new PaymentCallbackResultDto(true, PaymentErrorCode.None, order.Id, order.Status, walletDto, AlreadyProcessed: false);
    }

    private Modules.Economy.WalletDto? TryGetPaymentWallet(PaymentOrder order, string ledgerKey)
    {
        if (database.LedgerByKey.TryGetValue((order.PlayerId, ledgerKey), out var entry)
            && LedgerReceipt.TryDecodePayment(entry.ReferenceId, out var receipt))
        {
            return receipt.ToWallet(order.PlayerId, entry.CreatedAtUtc);
        }

        return database.Wallets.TryGetValue(order.PlayerId, out var wallet)
            ? InMemoryEconomyDatabase.ToDto(wallet)
            : null;
    }
}
