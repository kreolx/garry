using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Payments;
using Hogsmeade.Server.Modules.Payments.Providers;
using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed class EfPaymentStore(
    IDbContextFactory<HogsmeadeDbContext> contextFactory,
    ILogger<EfPaymentStore>? logger = null) : IPaymentStore
{
    private const string ProviderPaymentUniqueIndex = "ix_payment_orders_provider_payment_id";
    private const string AppOrderUniqueIndex = "ix_payment_orders_app_order_id";
    private const string ExternalItemUniqueIndex = "ix_payment_orders_provider_external_item_id";

    public Task<PaymentOrderResultDto> CreatePendingOrderAsync(
        Guid playerId,
        PaymentPackageDto package,
        string provider,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var isVkVotes = string.Equals(provider, VkVotesPaymentProvider.ProviderName, StringComparison.Ordinal);
            var expectedVotes = isVkVotes ? package.VotesAmount : null;
            var existing = await db.PaymentOrders
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.PlayerId == playerId && x.IdempotencyKey == idempotencyKey, ct);

            if (existing is not null)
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
                    PaymentDomain.ToDto(existing, package.PackageId),
                    "Idempotency key was already used with a different payment request.");
            }

            long? appOrderId = null;
            if (isVkVotes)
            {
                appOrderId = await db.Database
                    .SqlQueryRaw<long>("SELECT nextval('vk_votes_app_order_id_seq') AS \"Value\"")
                    .SingleAsync(ct);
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
                VotesAmount = isVkVotes ? package.VotesAmount : null,
                AppOrderId = appOrderId,
                Status = PaymentOrderStatus.Pending,
                CreatedAtUtc = PostgresTransactionRunner.UtcNow(),
            };

            await EfEconomyStore.EnsureAccountAsync(db, playerId, null, order.CreatedAtUtc, ct);
            db.PaymentOrders.Add(order);
            await db.SaveChangesAsync(ct);
            return new PaymentOrderResultDto(true, PaymentErrorCode.None, PaymentDomain.ToDto(order, package.PackageId));
        }, logger, cancellationToken);
    }

    public async Task<PaymentOrderDto?> AttachProviderPaymentIdAsync(
        Guid orderId,
        string providerPaymentId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
            {
                var order = await db.PaymentOrders.SingleOrDefaultAsync(x => x.Id == orderId, ct);
                if (order is null)
                {
                    return null;
                }

                if (order.Status == PaymentOrderStatus.Pending && order.ProviderPaymentId is null)
                {
                    var alreadyUsed = await db.PaymentOrders
                        .AsNoTracking()
                        .AnyAsync(x => x.ProviderPaymentId == providerPaymentId && x.Id != orderId, ct);
                    if (alreadyUsed)
                    {
                        throw new ProviderPaymentConflictException();
                    }

                    order.ProviderPaymentId = providerPaymentId;
                    await db.SaveChangesAsync(ct);
                }

                return PaymentDomain.ToDto(order);
            }, logger, cancellationToken);
        }
        catch (ProviderPaymentConflictException)
        {
            return null;
        }
        catch (DbUpdateException ex) when (PostgresTransactionRunner.IsUniqueViolation(ex, ProviderPaymentUniqueIndex))
        {
            return null;
        }
    }

    public Task<PaymentOrderDto?> SetConfirmationUrlAsync(
        Guid orderId,
        string confirmationUrl,
        CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var order = await db.PaymentOrders.SingleOrDefaultAsync(x => x.Id == orderId, ct);
            if (order is null || order.Status != PaymentOrderStatus.Pending)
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
            await db.SaveChangesAsync(ct);
            return PaymentDomain.ToDto(order);
        }, logger, cancellationToken);
    }

    public async Task<PaymentOrderDto?> PrepareVkVotesOrderAsync(
        Guid orderId,
        string externalItemId,
        string externalUserId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
            {
                var order = await LockOrderForUpdateAsync(db, orderId, ct);
                if (order is null
                    || !string.Equals(order.Provider, VkVotesPaymentProvider.ProviderName, StringComparison.Ordinal)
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

                var alreadyUsed = await db.PaymentOrders
                    .AsNoTracking()
                    .AnyAsync(x => x.Provider == order.Provider && x.ExternalItemId == externalItemId && x.Id != orderId, ct);
                if (alreadyUsed)
                {
                    return null;
                }

                order.ExternalItemId = externalItemId;
                order.ExternalUserId = externalUserId;
                await db.SaveChangesAsync(ct);
                return PaymentDomain.ToDto(order);
            }, logger, cancellationToken);
        }
        catch (DbUpdateException ex) when (PostgresTransactionRunner.IsUniqueViolation(ex, ExternalItemUniqueIndex))
        {
            return null;
        }
    }

    public async Task<PaymentOrderDto?> GetOrderByExternalItemIdAsync(
        string provider,
        string externalItemId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var order = await db.PaymentOrders
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Provider == provider && x.ExternalItemId == externalItemId, cancellationToken);
        return order is null ? null : PaymentDomain.ToDto(order);
    }

    public async Task<PaymentOrderDto?> BindVkVotesPlatformOrderAsync(
        Guid orderId,
        string providerPaymentId,
        string? providerItemId,
        bool isTestMode,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
            {
                var order = await LockOrderForUpdateAsync(db, orderId, ct);
                if (order is null
                    || !string.Equals(order.Provider, VkVotesPaymentProvider.ProviderName, StringComparison.Ordinal)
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
                    var alreadyUsed = await db.PaymentOrders
                        .AsNoTracking()
                        .AnyAsync(x => x.ProviderPaymentId == providerPaymentId && x.Id != orderId, ct);
                    if (alreadyUsed)
                    {
                        throw new ProviderPaymentConflictException();
                    }

                    order.ProviderPaymentId = providerPaymentId;
                }

                order.IsTestMode ??= isTestMode;
                if (providerItemId is not null)
                {
                    order.ProviderItemId ??= providerItemId;
                }

                await db.SaveChangesAsync(ct);
                return PaymentDomain.ToDto(order);
            }, logger, cancellationToken);
        }
        catch (ProviderPaymentConflictException)
        {
            return null;
        }
        catch (DbUpdateException ex) when (PostgresTransactionRunner.IsUniqueViolation(ex, ProviderPaymentUniqueIndex))
        {
            return null;
        }
    }

    public Task<PaymentOrderDto?> GetOrderAsync(Guid playerId, Guid orderId, CancellationToken cancellationToken = default)
    {
        return GetOrderInternalAsync(orderId, playerId, cancellationToken);
    }

    public Task<PaymentOrderDto?> GetOrderByIdAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        return GetOrderInternalAsync(orderId, null, cancellationToken);
    }

    public async Task<IReadOnlyList<PaymentOrderDto>> ListPendingOrdersAsync(
        string provider,
        DateTimeOffset olderThanUtc,
        int limit,
        CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var clampedLimit = Math.Clamp(limit, 1, 500);
        var orders = await db.PaymentOrders
            .AsNoTracking()
            .Where(x => x.Provider == provider
                && x.Status == PaymentOrderStatus.Pending
                && x.ProviderPaymentId != null
                && x.CreatedAtUtc <= olderThanUtc)
            .OrderBy(x => x.CreatedAtUtc)
            .Take(clampedLimit)
            .ToListAsync(cancellationToken);
        return orders.Select(x => PaymentDomain.ToDto(x)).ToList();
    }

    public async Task<PaymentCallbackResultDto> CompleteOrderAsync(
        string provider,
        VerifiedPaymentCallback callback,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
            {
                var ownerId = await db.PaymentOrders
                    .AsNoTracking()
                    .Where(x => x.Id == callback.OrderId)
                    .Select(x => (Guid?)x.PlayerId)
                    .SingleOrDefaultAsync(ct);

                if (ownerId is null)
                {
                    return PaymentDomain.CallbackFailure(PaymentErrorCode.OrderNotFound, callback.OrderId, null, "Payment order was not found.");
                }

                var wallet = await EfEconomyStore.LockWalletForUpdateAsync(db, ownerId.Value, ct);
                var order = await LockOrderForUpdateAsync(db, callback.OrderId, ct)
                    ?? await db.PaymentOrders.SingleAsync(x => x.Id == callback.OrderId, ct);

                var validation = PaymentDomain.ValidateCallback(order, provider, callback);
                if (validation != PaymentErrorCode.None)
                {
                    return PaymentDomain.CallbackFailure(validation, order.Id, order.Status, PaymentDomain.DescribeValidation(validation));
                }

                var ledgerKey = EconomyDomain.GetPaymentLedgerKey(order.Id);
                if (order.Status == PaymentOrderStatus.Completed)
                {
                    var existingEntry = await db.LedgerEntries
                        .AsNoTracking()
                        .SingleOrDefaultAsync(x => x.PlayerId == order.PlayerId && x.IdempotencyKey == ledgerKey, ct);
                    var existingWallet = existingEntry is not null && LedgerReceipt.TryDecodePayment(existingEntry.ReferenceId, out var receipt)
                        ? receipt.ToWallet(order.PlayerId, existingEntry.CreatedAtUtc)
                        : wallet is null ? null : InMemoryEconomyDatabase.ToDto(wallet);

                    return new PaymentCallbackResultDto(true, PaymentErrorCode.None, order.Id, order.Status, existingWallet, AlreadyProcessed: true);
                }

                var usedByOther = await db.PaymentOrders
                    .AsNoTracking()
                    .AnyAsync(x => x.ProviderPaymentId == callback.ProviderPaymentId && x.Id != order.Id, ct);
                if (usedByOther)
                {
                    throw new ProviderPaymentConflictException(order.Id, order.Status);
                }

                var now = PostgresTransactionRunner.UtcNow();
                if (wallet is null)
                {
                    wallet = InMemoryEconomyDatabase.CreateZeroWallet(order.PlayerId, now);
                    db.Wallets.Add(wallet);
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

                db.LedgerEntries.Add(EconomyDomain.CreatePaymentLedgerEntry(order.Id, order.PlayerId, order.GalleonsAmount, walletDto, now));
                await db.SaveChangesAsync(ct);

                return new PaymentCallbackResultDto(true, PaymentErrorCode.None, order.Id, order.Status, walletDto, AlreadyProcessed: false);
            }, logger, cancellationToken);
        }
        catch (ProviderPaymentConflictException ex)
        {
            return PaymentDomain.CallbackFailure(
                PaymentErrorCode.InvalidProviderPaymentId,
                ex.OrderId ?? callback.OrderId,
                ex.Status,
                "Provider payment id was already used for another order.");
        }
        catch (DbUpdateException ex) when (PostgresTransactionRunner.IsUniqueViolation(ex, ProviderPaymentUniqueIndex))
        {
            return PaymentDomain.CallbackFailure(
                PaymentErrorCode.InvalidProviderPaymentId,
                callback.OrderId,
                null,
                "Provider payment id was already used for another order.");
        }
    }

    public async Task<PaymentCallbackResultDto> RefundOrderAsync(
        string provider,
        VerifiedPaymentCallback callback,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
            {
                var ownerId = await db.PaymentOrders
                    .AsNoTracking()
                    .Where(x => x.Id == callback.OrderId)
                    .Select(x => (Guid?)x.PlayerId)
                    .SingleOrDefaultAsync(ct);

                if (ownerId is null)
                {
                    return PaymentDomain.CallbackFailure(PaymentErrorCode.OrderNotFound, callback.OrderId, null, "Payment order was not found.");
                }

                var wallet = await EfEconomyStore.LockWalletForUpdateAsync(db, ownerId.Value, ct);
                var order = await LockOrderForUpdateAsync(db, callback.OrderId, ct)
                    ?? await db.PaymentOrders.SingleAsync(x => x.Id == callback.OrderId, ct);

                var validation = PaymentDomain.ValidateRefund(order, provider, callback);
                if (validation != PaymentErrorCode.None)
                {
                    return PaymentDomain.CallbackFailure(validation, order.Id, order.Status, PaymentDomain.DescribeValidation(validation));
                }

                var refundKey = EconomyDomain.GetPaymentRefundLedgerKey(order.Id);
                if (order.Status == PaymentOrderStatus.Refunded)
                {
                    var existingEntry = await db.LedgerEntries
                        .AsNoTracking()
                        .SingleOrDefaultAsync(x => x.PlayerId == order.PlayerId && x.IdempotencyKey == refundKey, ct);
                    var existingWallet = existingEntry is not null && LedgerReceipt.TryDecodePayment(existingEntry.ReferenceId, out var receipt)
                        ? receipt.ToWallet(order.PlayerId, existingEntry.CreatedAtUtc)
                        : wallet is null ? null : InMemoryEconomyDatabase.ToDto(wallet);

                    return new PaymentCallbackResultDto(true, PaymentErrorCode.None, order.Id, order.Status, existingWallet, AlreadyProcessed: true);
                }

                var now = PostgresTransactionRunner.UtcNow();
                if (order.Status == PaymentOrderStatus.Pending)
                {
                    order.Status = PaymentOrderStatus.Cancelled;
                    order.RefundedAtUtc = now;
                    await db.SaveChangesAsync(ct);
                    var unchangedWallet = wallet is null ? null : InMemoryEconomyDatabase.ToDto(wallet);
                    return new PaymentCallbackResultDto(true, PaymentErrorCode.None, order.Id, order.Status, unchangedWallet, AlreadyProcessed: false);
                }

                if (wallet is null)
                {
                    wallet = InMemoryEconomyDatabase.CreateZeroWallet(order.PlayerId, now);
                    db.Wallets.Add(wallet);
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

                db.LedgerEntries.Add(EconomyDomain.CreatePaymentRefundLedgerEntry(order.Id, order.PlayerId, recovered, walletDto, now));
                await db.SaveChangesAsync(ct);

                return new PaymentCallbackResultDto(true, PaymentErrorCode.None, order.Id, order.Status, walletDto, AlreadyProcessed: false);
            }, logger, cancellationToken);
        }
        catch (DbUpdateException ex) when (PostgresTransactionRunner.IsUniqueViolation(ex, AppOrderUniqueIndex))
        {
            return PaymentDomain.CallbackFailure(
                PaymentErrorCode.InvalidProviderPaymentId,
                callback.OrderId,
                null,
                "App order id conflict.");
        }
    }

    private static Task<PaymentOrder?> LockOrderForUpdateAsync(HogsmeadeDbContext db, Guid orderId, CancellationToken cancellationToken) =>
        db.PaymentOrders
            .FromSqlInterpolated($"SELECT * FROM payment_orders WHERE id = {orderId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<PaymentOrderDto?> GetOrderInternalAsync(Guid orderId, Guid? playerId, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var order = playerId is { } owner
            ? await db.PaymentOrders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == orderId && x.PlayerId == owner, cancellationToken)
            : await db.PaymentOrders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == orderId, cancellationToken);
        return order is null ? null : PaymentDomain.ToDto(order);
    }

    private sealed class ProviderPaymentConflictException : Exception
    {
        public ProviderPaymentConflictException()
        {
        }

        public ProviderPaymentConflictException(Guid orderId, PaymentOrderStatus status)
        {
            OrderId = orderId;
            Status = status;
        }

        public Guid? OrderId { get; }
        public PaymentOrderStatus? Status { get; }
    }
}
