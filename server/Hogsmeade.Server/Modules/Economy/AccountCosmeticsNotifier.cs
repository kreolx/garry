namespace Hogsmeade.Server.Modules.Economy;

public interface IAccountCosmeticsNotifier
{
    IDisposable Subscribe(Action<Guid, IReadOnlyDictionary<string, string>> listener);

    void Notify(Guid accountId, IReadOnlyDictionary<string, string> equippedCosmetics);
}

public sealed class AccountCosmeticsNotifier : IAccountCosmeticsNotifier
{
    private readonly object _gate = new();
    private readonly List<Action<Guid, IReadOnlyDictionary<string, string>>> _listeners = new();

    public IDisposable Subscribe(Action<Guid, IReadOnlyDictionary<string, string>> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);

        lock (_gate)
        {
            _listeners.Add(listener);
        }

        return new Subscription(this, listener);
    }

    public void Notify(Guid accountId, IReadOnlyDictionary<string, string> equippedCosmetics)
    {
        Action<Guid, IReadOnlyDictionary<string, string>>[] listeners;
        lock (_gate)
        {
            listeners = _listeners.ToArray();
        }

        foreach (var listener in listeners)
        {
            try
            {
                listener(accountId, equippedCosmetics);
            }
            catch
            {
                // Isolate subscriber failures so a faulty listener cannot fail the settings update.
            }
        }
    }

    private void Unsubscribe(Action<Guid, IReadOnlyDictionary<string, string>> listener)
    {
        lock (_gate)
        {
            _listeners.Remove(listener);
        }
    }

    private sealed class Subscription(
        AccountCosmeticsNotifier owner,
        Action<Guid, IReadOnlyDictionary<string, string>> listener) : IDisposable
    {
        private AccountCosmeticsNotifier? _owner = owner;

        public void Dispose()
        {
            var current = Interlocked.Exchange(ref _owner, null);
            current?.Unsubscribe(listener);
        }
    }
}
