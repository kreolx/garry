namespace Hogsmeade.Server.Modules.Realtime;

public static class LockOrderGuard
{
    public const string EnableSwitch = "Hogsmeade.Realtime.EnableLockOrderGuard";

    [ThreadStatic]
    private static string? _heldLock;

    [ThreadStatic]
    private static int _heldDepth;

    public static bool IsEnabled { get; set; } = AppContext.TryGetSwitch(EnableSwitch, out var enabled) && enabled;

    public static Scope EnterPlayer(object gate) => Enter(gate, "player");

    public static Scope EnterInstance(object gate) => Enter(gate, "instance");

    public static Scope EnterSnapshot(object gate) => Enter(gate, "snapshot");

    private static Scope Enter(object gate, string name)
    {
        var tracked = false;
        if (IsEnabled)
        {
            if (_heldLock is null)
            {
                Monitor.Enter(gate);
                _heldLock = name;
                _heldDepth = 1;
                tracked = true;
            }
            else if (string.Equals(_heldLock, name, StringComparison.Ordinal))
            {
                Monitor.Enter(gate);
                _heldDepth++;
                tracked = true;
            }
            else
            {
                throw new InvalidOperationException($"Realtime lock order violation: attempted to enter '{name}' while holding '{_heldLock}'. Nested Realtime locks are forbidden.");
            }
        }
        else
        {
            Monitor.Enter(gate);
        }

        return new Scope(gate, tracked);
    }

    public struct Scope : IDisposable
    {
        private object? _gate;
        private readonly bool _tracked;

        internal Scope(object gate, bool tracked)
        {
            _gate = gate;
            _tracked = tracked;
        }

        public void Dispose()
        {
            var gate = Interlocked.Exchange(ref _gate, null);
            if (gate is null)
            {
                return;
            }

            if (_tracked)
            {
                _heldDepth--;
                if (_heldDepth <= 0)
                {
                    _heldDepth = 0;
                    _heldLock = null;
                }
            }

            Monitor.Exit(gate);
        }
    }
}
