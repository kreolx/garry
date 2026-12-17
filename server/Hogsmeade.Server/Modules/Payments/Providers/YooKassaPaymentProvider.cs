using System.Security.Claims;
using Hogsmeade.Server.Modules.Auth;
using Hogsmeade.Server.Persistence.Entities;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Payments.Providers;

public sealed class YooKassaPaymentProvider(
    IOptions<YooKassaOptions> options,
    IYooKassaApiClient apiClient,
    IHttpContextAccessor? httpContextAccessor = null,
    IYooKassaNotificationVerifier? notificationVerifier = null) : IPaymentProvider
{
    public const string ProviderName = "yookassa";

    public const string MiniAppRestrictedMessage =
        "Оплата через ЮKassa доступна только при открытии игры напрямую, не через VK.";

    public const string NotConfiguredMessage =
        "ЮKassa отключена или не настроена (требуются YooKassa:Enabled, ShopId, SecretKey и корректный ReturnUrl).";

    public string Name => ProviderName;

    public bool IsEnabled => options.Value.HasOfficialConfiguration;

    public Task<ProviderCreateOrderResult> CreateOrderAsync(
        PaymentOrder order,
        PaymentPackageDto package,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return Task.FromResult(new ProviderCreateOrderResult(PaymentProviderStatus.NotConfigured, Message: NotConfiguredMessage));
        }

        if (IsVkMiniAppSession(httpContextAccessor?.HttpContext?.User))
        {
            return Task.FromResult(new ProviderCreateOrderResult(PaymentProviderStatus.InvalidRequest, Message: MiniAppRestrictedMessage));
        }

        return apiClient.CreatePaymentAsync(order, package, cancellationToken);
    }

    public async Task<ProviderCallbackResult> VerifyCallbackAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return new ProviderCallbackResult(PaymentProviderStatus.NotConfigured, Message: NotConfiguredMessage);
        }

        var verifier = notificationVerifier ?? new YooKassaNotificationVerifier(options, apiClient);
        var notification = await verifier.VerifyNotificationAsync(context, cancellationToken);
        if (!notification.IsValid)
        {
            return new ProviderCallbackResult(
                PaymentProviderStatus.InvalidRequest,
                Message: notification.ErrorMessage ?? "Проверка уведомления ЮKassa не пройдена.");
        }

        if (notification.Kind != YooKassaNotificationKind.PaymentSucceeded || notification.Callback is null)
        {
            return new ProviderCallbackResult(
                PaymentProviderStatus.InvalidRequest,
                Message: "Уведомление ЮKassa не является подтверждением успешной оплаты (payment.succeeded).");
        }

        return new ProviderCallbackResult(PaymentProviderStatus.Available, notification.Callback);
    }

    public async Task<VerifiedPaymentCallback?> GetVerifiedCompletionAsync(
        PaymentOrderDto order,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled
            || string.IsNullOrWhiteSpace(order.ProviderPaymentId)
            || order.Status != PaymentOrderStatus.Pending)
        {
            return null;
        }

        var payment = await apiClient.GetPaymentAsync(order.ProviderPaymentId, cancellationToken);
        if (payment is null)
        {
            return null;
        }

        if (!string.Equals(payment.Id, order.ProviderPaymentId, StringComparison.Ordinal)
            || payment.OrderId != order.OrderId
            || !string.Equals(payment.Status, "succeeded", StringComparison.Ordinal)
            || !payment.Paid
            || payment.AmountMinorUnits != order.AmountMinorUnits
            || !string.Equals(payment.Currency, order.Currency, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new VerifiedPaymentCallback(
            order.OrderId,
            payment.Id,
            payment.AmountMinorUnits,
            payment.Currency);
    }

    internal static bool IsVkMiniAppSession(ClaimsPrincipal? user) =>
        string.Equals(user?.FindFirstValue(AuthModule.ProviderClaim), "vk_mini_app", StringComparison.Ordinal);
}
