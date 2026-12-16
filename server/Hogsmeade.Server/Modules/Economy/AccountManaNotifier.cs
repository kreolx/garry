namespace Hogsmeade.Server.Modules.Economy;

public interface IAccountManaNotifier
{
    IDisposable Subscribe(Action<Guid, ManaStateDto> listener);

    void Notify(Guid accountId, ManaStateDto mana);
}

public sealed class AccountManaNotifier : IAccountManaNotifier
{
    private readonly object _gate = new();
    private readonly List<Action<Guid, ManaStateDto>> _listeners = new();

    public IDisposable Subscribe(Action<Guid, ManaStateDto> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);

        lock (_gate)
        {
            _listeners.Add(listener);
        }

        return new Subscription(this, listener);
    }

    public void Notify(Guid accountId, ManaStateDto mana)
    {
        Action<Guid, ManaStateDto>[] listeners;
        lock (_gate)
        {
            listeners = _listeners.ToArray();
        }

        foreach (var listener in listeners)
        {
            try
            {
                listener(accountId, mana);
            }
            catch
            {
                // Isolate subscriber failures so a faulty listener cannot fail the mana update.
            }
        }
    }

    private void Unsubscribe(Action<Guid, ManaStateDto> listener)
    {
        lock (_gate)
        {
            _listeners.Remove(listener);
        }
    }

    private sealed class Subscription(
        AccountManaNotifier owner,
        Action<Guid, ManaStateDto> listener) : IDisposable
    {
        private AccountManaNotifier? _owner = owner;

        public void Dispose()
        {
            var current = Interlocked.Exchange(ref _owner, null);
            current?.Unsubscribe(listener);
        }
    }
}
