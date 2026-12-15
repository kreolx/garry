using Hogsmeade.Server.Persistence.Entities;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Payments.Providers;

public sealed record VkVotesVerificationResult(
    bool IsValid,
    VerifiedPaymentCallback? Callback = null,
    string? ErrorMessage = null);

public interface IVkVotesCallbackVerifier
{
    Task<VkVotesVerificationResult> VerifyAsync(HttpContext context, CancellationToken cancellationToken);
}

public interface IVkVotesOrderClient
{
    Task<ProviderCreateOrderResult> CreateOrderAsync(PaymentOrder order, PaymentPackageDto package, CancellationToken cancellationToken);
}

public sealed class VkVotesPaymentProvider(
    IOptions<VkVotesOptions> options,
    IServiceProvider serviceProvider) : IPaymentProvider
{
    public const string ProviderName = "vk_votes";

    private const string NotConfiguredMessage =
        "VK Votes is disabled until VkVotes:Enabled, AppId and Secret are configured and IVkVotesCallbackVerifier is registered.";

    public string Name => ProviderName;

    public bool IsEnabled =>
        HasOfficialConfiguration && serviceProvider.GetService<IVkVotesCallbackVerifier>() is not null;

    private bool HasOfficialConfiguration => options.Value.HasOfficialConfiguration;

    public Task<ProviderCreateOrderResult> CreateOrderAsync(PaymentOrder order, PaymentPackageDto package, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return Task.FromResult(new ProviderCreateOrderResult(PaymentProviderStatus.NotConfigured, Message: NotConfiguredMessage));
        }

        var orderClient = serviceProvider.GetService<IVkVotesOrderClient>();
        return orderClient is null
            ? Task.FromResult(new ProviderCreateOrderResult(
                PaymentProviderStatus.Unsupported,
                Message: "VK Votes order creation requires an official IVkVotesOrderClient; no VK API client is configured."))
            : orderClient.CreateOrderAsync(order, package, cancellationToken);
    }

    public Task<ProviderCallbackResult> VerifyCallbackAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var verifier = HasOfficialConfiguration ? serviceProvider.GetService<IVkVotesCallbackVerifier>() : null;
        if (verifier is null)
        {
            return Task.FromResult(new ProviderCallbackResult(PaymentProviderStatus.NotConfigured, Message: NotConfiguredMessage));
        }

        return VerifyWithVerifierAsync(verifier, context, cancellationToken);
    }

    private static async Task<ProviderCallbackResult> VerifyWithVerifierAsync(
        IVkVotesCallbackVerifier verifier,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var result = await verifier.VerifyAsync(context, cancellationToken);
        if (!result.IsValid || result.Callback is null)
        {
            return new ProviderCallbackResult(PaymentProviderStatus.InvalidRequest, Message: result.ErrorMessage ?? "VK Votes callback verification failed.");
        }

        return new ProviderCallbackResult(PaymentProviderStatus.Available, result.Callback);
    }
}
