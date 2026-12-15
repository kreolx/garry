using System.Globalization;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Payments.Providers;

public enum VkVotesNotificationKind
{
    None = 0,
    GetItem = 1,
    Chargeable = 2,
    Refunded = 3,
}

public sealed record VkVotesItemInfo(
    string ItemId,
    string Title,
    string? PhotoUrl,
    long Price);

public sealed record VkVotesNotificationResult(
    bool IsValid,
    VkVotesNotificationKind Kind = VkVotesNotificationKind.None,
    int ErrorCode = 0,
    bool Critical = true,
    string? ErrorMessage = null,
    long VkOrderId = 0,
    long? AppOrderId = null,
    VerifiedPaymentCallback? Callback = null,
    VkVotesItemInfo? Item = null);

public sealed class VkVotesCallbackVerifier(
    IOptions<VkVotesOptions> options,
    IPaymentStore store,
    IPaymentCatalog catalog) : IVkVotesCallbackVerifier
{
    public async Task<VkVotesVerificationResult> VerifyAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var result = await VerifyNotificationAsync(context, cancellationToken);
        return result.IsValid && result.Kind == VkVotesNotificationKind.Chargeable
            ? new VkVotesVerificationResult(true, result.Callback)
            : new VkVotesVerificationResult(false, ErrorMessage: result.ErrorMessage ?? "Not a chargeable VK Votes notification.");
    }

    public async Task<VkVotesNotificationResult> VerifyNotificationAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var configuration = options.Value;
        if (!configuration.HasOfficialConfiguration)
        {
            return Invalid(2, false, "VK Votes is not configured.");
        }

        var form = await VkVotesFormParser.ReadFormAsync(context.Request, cancellationToken);
        if (form is null)
        {
            return Invalid(11, true, "Malformed form-urlencoded body.");
        }

        if (!VkVotesFormParser.VerifySignature(form, configuration.Secret!))
        {
            return Invalid(10, true, "Несовпадение вычисленной и переданной подписи параметров.");
        }

        if (!TryGetPositiveInt64(form, "app_id", out var appId)
            || !long.TryParse(configuration.AppId, NumberStyles.None, CultureInfo.InvariantCulture, out var expectedAppId)
            || appId != expectedAppId)
        {
            return Invalid(11, true, "Parameter 'app_id' does not match the configured application.");
        }

        var notificationType = Get(form, "notification_type");
        var isTest = notificationType switch
        {
            "get_item" or "order_status_change" => false,
            "get_item_test" or "order_status_change_test" => true,
            _ => (bool?)null,
        };
        if (isTest is null || notificationType is null)
        {
            return Invalid(11, true, "Unsupported 'notification_type'.");
        }

        if (!TryGetPositiveInt64(form, "order_id", out var vkOrderId)
            || !TryGetPositiveInt64(form, "user_id", out var userId)
            || !TryGetPositiveInt64(form, "receiver_id", out var receiverId)
            || receiverId != userId)
        {
            return Invalid(11, true, "Invalid 'order_id', 'user_id' or 'receiver_id'.");
        }

        var itemToken = Get(form, "item");
        if (string.IsNullOrWhiteSpace(itemToken) || itemToken.Length > 64)
        {
            return Invalid(11, true, "Parameter 'item' is missing or exceeds 64 characters.");
        }

        var order = await store.GetOrderByExternalItemIdAsync(VkVotesPaymentProvider.ProviderName, itemToken, cancellationToken);
        if (order is null || order.AppOrderId is not > 0 || order.VotesAmount is not > 0)
        {
            return Invalid(20, true, "Товара или заказа не существует.");
        }

        var externalUserId = userId.ToString(CultureInfo.InvariantCulture);
        if (!string.Equals(order.ExternalUserId, externalUserId, StringComparison.Ordinal))
        {
            return Invalid(22, true, "Пользователь, указанный в параметре запроса, не совпадает с владельцем заказа.");
        }

        var isGetItem = notificationType.StartsWith("get_item", StringComparison.Ordinal);
        var providerPaymentId = $"vk_votes:{(isTest.Value ? "test" : "live")}:{vkOrderId}";
        var rawProviderItemId = isGetItem ? null : Get(form, "item_id");
        var providerItemId = string.IsNullOrWhiteSpace(rawProviderItemId) ? null : rawProviderItemId;
        var bound = await store.BindVkVotesPlatformOrderAsync(
            order.OrderId,
            providerPaymentId,
            providerItemId,
            isTest.Value,
            cancellationToken);
        if (bound is null)
        {
            return Invalid(11, true, "Order is already bound to a different VK order, mode or item.");
        }

        if (isGetItem)
        {
            if (bound.Status != Persistence.Entities.PaymentOrderStatus.Pending
                || !catalog.TryGet(catalog.FindPackageId(bound.GalleonsAmount, bound.AmountMinorUnits, bound.Currency), out var package))
            {
                return Invalid(20, true, "Товара не существует или заказ уже обработан.");
            }

            return new VkVotesNotificationResult(
                true,
                VkVotesNotificationKind.GetItem,
                VkOrderId: vkOrderId,
                AppOrderId: bound.AppOrderId,
                Item: new VkVotesItemInfo(itemToken, package.Title, configuration.ItemPhotoUrl, bound.VotesAmount!.Value));
        }

        var status = Get(form, "status");
        if (!TryGetNonNegativeInt64(form, "item_price", out var itemPrice) || itemPrice != bound.VotesAmount!.Value)
        {
            return Invalid(11, true, "Parameter 'item_price' does not match the order price.");
        }

        var callback = new VerifiedPaymentCallback(
            bound.OrderId,
            providerPaymentId,
            bound.AmountMinorUnits,
            bound.Currency,
            bound.PlayerId,
            bound.VotesAmount,
            isTest.Value,
            externalUserId,
            string.IsNullOrWhiteSpace(providerItemId) ? null : providerItemId);

        if (string.Equals(status, "chargeable", StringComparison.Ordinal))
        {
            return new VkVotesNotificationResult(
                true,
                VkVotesNotificationKind.Chargeable,
                VkOrderId: vkOrderId,
                AppOrderId: bound.AppOrderId,
                Callback: callback);
        }

        if (string.Equals(status, "refunded", StringComparison.Ordinal))
        {
            return new VkVotesNotificationResult(
                true,
                VkVotesNotificationKind.Refunded,
                VkOrderId: vkOrderId,
                AppOrderId: bound.AppOrderId,
                Callback: callback);
        }

        return Invalid(11, true, "Unsupported 'status'.");
    }

    private static string? Get(IReadOnlyDictionary<string, string> form, string key) =>
        form.TryGetValue(key, out var value) ? value : null;

    private static bool TryGetPositiveInt64(IReadOnlyDictionary<string, string> form, string key, out long value) =>
        long.TryParse(Get(form, key), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;

    private static bool TryGetNonNegativeInt64(IReadOnlyDictionary<string, string> form, string key, out long value) =>
        long.TryParse(Get(form, key), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 0;

    private static VkVotesNotificationResult Invalid(int errorCode, bool critical, string message) =>
        new(false, ErrorCode: errorCode, Critical: critical, ErrorMessage: message);
}
