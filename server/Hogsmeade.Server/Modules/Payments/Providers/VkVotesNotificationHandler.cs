using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Payments.Providers;

public sealed record VkVotesHttpResult(int StatusCode, object Payload);

public sealed class VkVotesNotificationHandler(
    IOptions<VkVotesOptions> options,
    VkVotesCallbackVerifier verifier,
    IPaymentService payments,
    ILogger<VkVotesNotificationHandler>? logger = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public JsonSerializerOptions SerializerOptions => JsonOptions;

    public async Task<VkVotesHttpResult> HandleAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!options.Value.HasOfficialConfiguration)
        {
            return new VkVotesHttpResult(
                StatusCodes.Status503ServiceUnavailable,
                Error(2, "VK Votes is not configured on this server.", critical: false));
        }

        try
        {
            return await ProcessAsync(context, cancellationToken);
        }
        catch (Exception ex) when (ex is DbException or TimeoutException)
        {
            logger?.LogWarning(ex, "Temporary storage failure while processing a VK Votes notification; requesting VK retry.");
            return new VkVotesHttpResult(
                StatusCodes.Status200OK,
                Error(2, "Temporary server error. Please retry the notification.", critical: false));
        }
    }

    private async Task<VkVotesHttpResult> ProcessAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var notification = await verifier.VerifyNotificationAsync(context, cancellationToken);
        if (!notification.IsValid)
        {
            return new VkVotesHttpResult(
                StatusCodes.Status200OK,
                Error(notification.ErrorCode, notification.ErrorMessage ?? "VK Votes notification rejected.", notification.Critical));
        }

        switch (notification.Kind)
        {
            case VkVotesNotificationKind.GetItem when notification.Item is { } item:
                return new VkVotesHttpResult(
                    StatusCodes.Status200OK,
                    new
                    {
                        response = new
                        {
                            item_id = item.ItemId,
                            title = item.Title,
                            photo_url = item.PhotoUrl,
                            price = item.Price,
                        },
                    });

            case VkVotesNotificationKind.Chargeable when notification.Callback is { } chargeCallback:
            {
                var completion = await payments.ProcessVerifiedCallbackAsync(VkVotesPaymentProvider.ProviderName, chargeCallback, cancellationToken);
                return completion.Success
                    ? SuccessEnvelope(notification)
                    : FailureEnvelope(completion.ErrorCode, completion.Message);
            }

            case VkVotesNotificationKind.Refunded when notification.Callback is { } refundCallback:
            {
                var refund = await payments.ProcessRefundAsync(VkVotesPaymentProvider.ProviderName, refundCallback, cancellationToken);
                return refund.Success
                    ? SuccessEnvelope(notification)
                    : FailureEnvelope(refund.ErrorCode, refund.Message);
            }

            default:
                return new VkVotesHttpResult(
                    StatusCodes.Status200OK,
                    Error(11, "Unsupported VK Votes notification.", critical: true));
        }
    }

    private static VkVotesHttpResult SuccessEnvelope(VkVotesNotificationResult notification) =>
        new(
            StatusCodes.Status200OK,
            new
            {
                response = new
                {
                    order_id = notification.VkOrderId,
                    app_order_id = notification.AppOrderId,
                },
            });

    private static VkVotesHttpResult FailureEnvelope(PaymentErrorCode errorCode, string? message)
    {
        var (code, critical) = errorCode switch
        {
            PaymentErrorCode.ProviderNotConfigured or PaymentErrorCode.ProviderUnsupported or PaymentErrorCode.Overflow => (2, false),
            PaymentErrorCode.InvalidUser => (22, true),
            PaymentErrorCode.InvalidAmount or PaymentErrorCode.ProviderMismatch or PaymentErrorCode.InvalidProviderPaymentId or PaymentErrorCode.OrderNotPayable => (11, true),
            _ => (100, true),
        };
        return new VkVotesHttpResult(
            StatusCodes.Status200OK,
            Error(code, message ?? "Payment processing failed.", critical));
    }

    private static object Error(int code, string message, bool critical) =>
        new
        {
            error = new
            {
                error_code = code,
                error_msg = message,
                critical,
            },
        };
}
