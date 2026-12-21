using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Economy;

public sealed class ManaOptions
{
    public const double DefaultRegenerationPercentPerMinute = 100.0 / 3.0; // 100% маны за 3 минуты (~33.33%/мин)

    public double RegenerationPercentPerMinute { get; set; } = DefaultRegenerationPercentPerMinute;

    public double ResolveRegenerationPercentPerMinute() =>
        double.IsFinite(RegenerationPercentPerMinute) && RegenerationPercentPerMinute >= 0
            ? RegenerationPercentPerMinute
            : DefaultRegenerationPercentPerMinute;
}

internal sealed class StaticManaOptionsMonitor(ManaOptions options) : IOptionsMonitor<ManaOptions>
{
    internal static readonly StaticManaOptionsMonitor Default = new(new ManaOptions());

    public ManaOptions CurrentValue => options;

    public ManaOptions Get(string? name) => options;

    public IDisposable OnChange(Action<ManaOptions, string?> listener) => NullDisposable.Instance;

    private sealed class NullDisposable : IDisposable
    {
        internal static readonly NullDisposable Instance = new();
        public void Dispose() { }
    }
}
