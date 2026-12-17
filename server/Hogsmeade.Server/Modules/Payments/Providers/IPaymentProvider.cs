using Hogsmeade.Server.Persistence.Entities;

namespace Hogsmeade.Server.Modules.Payments.Providers;

public enum PaymentProviderStatus
{
    Available = 0,
    NotConfigured = 1,
    Unsupported = 2,
    InvalidRequest = 3,
}

public sealed record ProviderCreateOrderResult(
    PaymentProviderStatus Status,
    string? ProviderPaymentId = null,
    string? ConfirmationUrl = null,
    string? Message = null,
    bool AwaitsPlatformPaymentId = false);

public sealed record ProviderCallbackResult(
    PaymentProviderStatus Status,
    VerifiedPaymentCallback? Callback = null,
    string? Message = null);

public interface IPaymentProvider
{
    string Name { get; }
    bool IsEnabled { get; }
    Task<ProviderCreateOrderResult> CreateOrderAsync(PaymentOrder order, PaymentPackageDto package, CancellationToken cancellationToken);
    Task<ProviderCallbackResult> VerifyCallbackAsync(HttpContext context, CancellationToken cancellationToken);

    Task<VerifiedPaymentCallback?> GetVerifiedCompletionAsync(PaymentOrderDto order, CancellationToken cancellationToken) =>
        Task.FromResult<VerifiedPaymentCallback?>(null);
}

public interface IPaymentProviderResolver
{
    IPaymentProvider Default { get; }
    IReadOnlyList<IPaymentProvider> All { get; }
    IPaymentProvider? Find(string? name);
}

public sealed class PaymentProviderResolver(IEnumerable<IPaymentProvider> providers) : IPaymentProviderResolver
{
    private readonly IReadOnlyList<IPaymentProvider> _providers = providers.ToArray();

    public IReadOnlyList<IPaymentProvider> All => _providers;

    public IPaymentProvider Default =>
        _providers.FirstOrDefault(x => x.IsEnabled) ?? _providers[0];

    public IPaymentProvider? Find(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? Default
            : _providers.FirstOrDefault(x => string.Equals(x.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
}
