using Hogsmeade.Server.Persistence.Entities;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Payments.Providers;

public sealed class MockPaymentProvider(
    IHostEnvironment environment,
    IOptions<PaymentsOptions> options) : IPaymentProvider
{
    public const string ProviderName = "mock";

    public string Name => ProviderName;

    public bool IsEnabled => environment.IsDevelopment() && options.Value.MockEnabled;

    public Task<ProviderCreateOrderResult> CreateOrderAsync(PaymentOrder order, PaymentPackageDto package, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return Task.FromResult(new ProviderCreateOrderResult(
                PaymentProviderStatus.NotConfigured,
                Message: "Mock payments require the Development environment and MockPayments:Enabled=true."));
        }

        return Task.FromResult(new ProviderCreateOrderResult(
            PaymentProviderStatus.Available,
            ProviderPaymentId: $"mock_{order.Id:N}",
            ConfirmationUrl: $"/api/payments/orders/{order.Id:D}/mock-callback"));
    }

    public async Task<ProviderCallbackResult> VerifyCallbackAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return new ProviderCallbackResult(
                PaymentProviderStatus.NotConfigured,
                Message: "Mock payments require the Development environment and MockPayments:Enabled=true.");
        }

        var configuredSecret = options.Value.MockSharedSecret;
        if (!string.IsNullOrEmpty(configuredSecret))
        {
            var providedSecret = context.Request.Headers["X-Mock-Secret"].ToString();
            if (!string.Equals(providedSecret, configuredSecret, StringComparison.Ordinal))
            {
                return new ProviderCallbackResult(PaymentProviderStatus.InvalidRequest, Message: "Invalid mock callback secret.");
            }
        }

        MockCallbackPayload? payload;
        try
        {
            payload = await context.Request.ReadFromJsonAsync<MockCallbackPayload>(cancellationToken);
        }
        catch (Exception ex) when (ex is BadHttpRequestException or System.Text.Json.JsonException or NotSupportedException)
        {
            return new ProviderCallbackResult(PaymentProviderStatus.InvalidRequest, Message: "Malformed mock callback payload.");
        }

        if (payload is null
            || payload.OrderId == Guid.Empty
            || string.IsNullOrWhiteSpace(payload.ProviderPaymentId)
            || payload.AmountMinorUnits <= 0
            || string.IsNullOrWhiteSpace(payload.Currency))
        {
            return new ProviderCallbackResult(PaymentProviderStatus.InvalidRequest, Message: "Mock callback requires orderId, providerPaymentId, positive amountMinorUnits and currency.");
        }

        return new ProviderCallbackResult(
            PaymentProviderStatus.Available,
            new VerifiedPaymentCallback(
                payload.OrderId,
                payload.ProviderPaymentId,
                payload.AmountMinorUnits,
                payload.Currency,
                payload.PlayerId));
    }

    private sealed record MockCallbackPayload(
        Guid OrderId,
        string? ProviderPaymentId,
        long AmountMinorUnits,
        string? Currency,
        Guid? PlayerId);
}
