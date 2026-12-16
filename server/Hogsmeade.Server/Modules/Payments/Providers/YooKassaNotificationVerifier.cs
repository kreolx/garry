using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Payments.Providers;

public enum YooKassaNotificationKind
{
    None = 0,
    PaymentSucceeded = 1,
    PaymentCanceled = 2,
    RefundSucceeded = 3,
}

public sealed record YooKassaNotificationResult(
    bool IsValid,
    YooKassaNotificationKind Kind = YooKassaNotificationKind.None,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    VerifiedPaymentCallback? Callback = null,
    bool IsPartialRefund = false,
    string? RefundId = null,
    string? PaymentId = null);

public interface IYooKassaNotificationVerifier
{
    Task<YooKassaNotificationResult> VerifyNotificationAsync(HttpContext context, CancellationToken cancellationToken);
}

public sealed class YooKassaNotificationVerifier(
    IOptions<YooKassaOptions> options,
    IYooKassaApiClient apiClient) : IYooKassaNotificationVerifier
{
    public const int MaxBodyBytes = 65_536;

    public async Task<YooKassaNotificationResult> VerifyNotificationAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!options.Value.HasOfficialConfiguration)
        {
            return Invalid("yookassa_not_configured", "ЮKassa не настроена на сервере.");
        }

        var rawBody = await ReadBodyAsync(context.Request, cancellationToken);
        if (rawBody is null)
        {
            return Invalid("invalid_notification", "Тело уведомления пустое, превышает 64 КиБ или не является корректным UTF-8.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(rawBody);
        }
        catch (JsonException)
        {
            return Invalid("invalid_notification", "Тело уведомления не является корректным JSON.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || (root.TryGetProperty("type", out var typeElement)
                    && (typeElement.ValueKind != JsonValueKind.String || !string.Equals(typeElement.GetString(), "notification", StringComparison.Ordinal)))
                || !TryGetString(root, "event", out var eventName)
                || !root.TryGetProperty("object", out var notificationObject)
                || notificationObject.ValueKind != JsonValueKind.Object)
            {
                return Invalid("invalid_notification", "Некорректный формат уведомления ЮKassa.");
            }

            switch (eventName)
            {
                case "payment.succeeded":
                    return await VerifyPaymentAsync(notificationObject, expectSucceeded: true, cancellationToken);
                case "payment.canceled":
                    return await VerifyPaymentAsync(notificationObject, expectSucceeded: false, cancellationToken);
                case "refund.succeeded":
                    return await VerifyRefundAsync(notificationObject, cancellationToken);
                default:
                    return new YooKassaNotificationResult(true);
            }
        }
    }

    private async Task<YooKassaNotificationResult> VerifyPaymentAsync(
        JsonElement notificationObject,
        bool expectSucceeded,
        CancellationToken cancellationToken)
    {
        if (!TryGetString(notificationObject, "id", out var paymentId)
            || !YooKassaApiClient.IsValidObjectId(paymentId)
            || !TryGetNotificationOrderId(notificationObject, out var notificationOrderId))
        {
            return Invalid("invalid_notification", "В уведомлении отсутствует корректный id платежа или metadata.order_id.");
        }

        var payment = await apiClient.GetPaymentAsync(paymentId, cancellationToken);
        var expectedStatus = expectSucceeded ? "succeeded" : "canceled";
        if (payment is null
            || !string.Equals(payment.Id, paymentId, StringComparison.Ordinal)
            || !string.Equals(payment.Status, expectedStatus, StringComparison.Ordinal)
            || (expectSucceeded && !payment.Paid)
            || payment.OrderId is not { } orderId
            || orderId == Guid.Empty
            || orderId != notificationOrderId
            || payment.AmountMinorUnits <= 0
            || string.IsNullOrWhiteSpace(payment.Currency))
        {
            return Invalid("payment_verification_failed", "Данные платежа в ЮKassa не прошли проверку.");
        }

        var callback = new VerifiedPaymentCallback(orderId, payment.Id, payment.AmountMinorUnits, payment.Currency);
        return new YooKassaNotificationResult(
            true,
            expectSucceeded ? YooKassaNotificationKind.PaymentSucceeded : YooKassaNotificationKind.PaymentCanceled,
            Callback: callback,
            PaymentId: payment.Id);
    }

    private async Task<YooKassaNotificationResult> VerifyRefundAsync(
        JsonElement notificationObject,
        CancellationToken cancellationToken)
    {
        if (!TryGetString(notificationObject, "id", out var refundId)
            || !YooKassaApiClient.IsValidObjectId(refundId))
        {
            return Invalid("invalid_notification", "В уведомлении отсутствует корректный id возврата.");
        }

        var refund = await apiClient.GetRefundAsync(refundId, cancellationToken);
        if (refund is null
            || !string.Equals(refund.Status, "succeeded", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(refund.PaymentId)
            || refund.AmountMinorUnits <= 0
            || string.IsNullOrWhiteSpace(refund.Currency))
        {
            return Invalid("refund_verification_failed", "Данные возврата в ЮKassa не прошли проверку.");
        }

        var payment = await apiClient.GetPaymentAsync(refund.PaymentId, cancellationToken);
        if (payment is null
            || !string.Equals(payment.Id, refund.PaymentId, StringComparison.Ordinal)
            || payment.OrderId is not { } orderId
            || orderId == Guid.Empty
            || payment.AmountMinorUnits <= 0
            || string.IsNullOrWhiteSpace(payment.Currency)
            || !string.Equals(refund.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase))
        {
            return Invalid("refund_verification_failed", "Платёж для возврата в ЮKassa не прошёл проверку.");
        }

        if (refund.AmountMinorUnits != payment.AmountMinorUnits)
        {
            return new YooKassaNotificationResult(
                true,
                YooKassaNotificationKind.RefundSucceeded,
                IsPartialRefund: true,
                RefundId: refund.Id,
                PaymentId: payment.Id);
        }

        var callback = new VerifiedPaymentCallback(orderId, payment.Id, payment.AmountMinorUnits, payment.Currency);
        return new YooKassaNotificationResult(
            true,
            YooKassaNotificationKind.RefundSucceeded,
            Callback: callback,
            RefundId: refund.Id,
            PaymentId: payment.Id);
    }

    private static bool TryGetNotificationOrderId(JsonElement notificationObject, out Guid orderId)
    {
        orderId = Guid.Empty;
        return notificationObject.TryGetProperty("metadata", out var metadata)
            && metadata.ValueKind == JsonValueKind.Object
            && TryGetString(metadata, "order_id", out var rawOrderId)
            && Guid.TryParse(rawOrderId, out orderId)
            && orderId != Guid.Empty;
    }

    private static bool TryGetString(JsonElement element, string propertyName, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(property.GetString()))
        {
            return false;
        }

        value = property.GetString()!;
        return true;
    }

    private static async Task<string?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength is > MaxBodyBytes)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        if (buffer.Length == 0)
        {
            return null;
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(buffer.ToArray());
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static YooKassaNotificationResult Invalid(string errorCode, string message) =>
        new(false, ErrorCode: errorCode, ErrorMessage: message);
}
