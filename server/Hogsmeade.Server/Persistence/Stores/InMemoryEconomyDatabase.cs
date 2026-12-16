using System.Collections.Concurrent;
using Hogsmeade.Server.Persistence.Entities;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed class InMemoryEconomyDatabase
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _playerLocks = new();
    private readonly ConcurrentDictionary<string, Guid> _providerPaymentOwners = new(StringComparer.Ordinal);
    private long _appOrderIdCounter;

    internal long NextAppOrderId() => Interlocked.Increment(ref _appOrderIdCounter);

    internal Dictionary<Guid, Account> Accounts { get; } = [];
    internal Dictionary<Guid, Wallet> Wallets { get; } = [];
    internal Dictionary<(Guid PlayerId, string IdempotencyKey), LedgerEntry> LedgerByKey { get; } = [];
    internal List<LedgerEntry> LedgerEntries { get; } = [];
    internal Dictionary<(Guid PlayerId, string ItemId), InventoryItem> Inventory { get; } = [];
    internal Dictionary<Guid, PaymentOrder> PaymentOrders { get; } = [];
    internal Dictionary<(Guid PlayerId, string IdempotencyKey), PaymentOrder> PaymentOrdersByKey { get; } = [];

    internal async Task<IDisposable> LockPlayerAsync(Guid playerId, CancellationToken cancellationToken)
    {
        var gate = _playerLocks.GetOrAdd(playerId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        return new Releaser(gate);
    }

    internal bool TryReserveProviderPaymentId(string providerPaymentId, Guid orderId) =>
        _providerPaymentOwners.TryAdd(providerPaymentId, orderId);

    internal bool IsProviderPaymentIdOwnedBy(string providerPaymentId, Guid orderId) =>
        _providerPaymentOwners.TryGetValue(providerPaymentId, out var ownerId) && ownerId == orderId;

    internal static Wallet CreateZeroWallet(Guid playerId, DateTimeOffset now) => new()
    {
        PlayerId = playerId,
        Galleons = 0,
        Tickets = 0,
        Version = 0,
        UpdatedAtUtc = now,
        CurrentMana = Modules.Economy.ManaDomain.BaseMaxMana,
        ManaUpdatedAtUtc = now,
    };

    internal static Modules.Economy.WalletDto ToDto(Wallet wallet) =>
        new(wallet.PlayerId, wallet.Galleons, wallet.Tickets, wallet.Version, wallet.UpdatedAtUtc);

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _gate = gate;

        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}
