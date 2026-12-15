using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using Hogsmeade.Server.Modules.Auth;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Payments.Providers;

public sealed class VkVotesOrderClient(
    IOptions<VkVotesOptions> options,
    IPaymentStore store,
    IHttpContextAccessor httpContextAccessor) : IVkVotesOrderClient
{
    public async Task<ProviderCreateOrderResult> CreateOrderAsync(
        PaymentOrder order,
        PaymentPackageDto package,
        CancellationToken cancellationToken)
    {
        if (!options.Value.HasOfficialConfiguration || package.VotesAmount is not > 0 || order.VotesAmount != package.VotesAmount)
        {
            return new ProviderCreateOrderResult(
                PaymentProviderStatus.NotConfigured,
                Message: "Package does not have a configured VK Votes price.");
        }

        var user = httpContextAccessor.HttpContext?.User;
        if (!TryResolveMiniAppUser(user, options.Value.AppId!, out var externalUserId))
        {
            return new ProviderCreateOrderResult(
                PaymentProviderStatus.NotConfigured,
                Message: "VK Votes purchases require an authenticated VK Mini App session; standalone browser sessions cannot pay with VK Votes.");
        }

        var externalItemId = order.ExternalItemId ?? RandomNumberGenerator.GetHexString(32).ToLowerInvariant();
        var prepared = await store.PrepareVkVotesOrderAsync(order.Id, externalItemId, externalUserId, cancellationToken);
        if (prepared is null)
        {
            return new ProviderCreateOrderResult(
                PaymentProviderStatus.InvalidRequest,
                Message: "Payment order is not pending or is already bound to another VK user.");
        }

        return new ProviderCreateOrderResult(
            PaymentProviderStatus.Available,
            ProviderPaymentId: null,
            ConfirmationUrl: null,
            Message: "vk_webapp_show_order_box",
            AwaitsPlatformPaymentId: true);
    }

    private static bool TryResolveMiniAppUser(ClaimsPrincipal? user, string expectedAppId, out string externalUserId)
    {
        externalUserId = string.Empty;
        if (user?.Identity?.IsAuthenticated != true
            || !string.Equals(user.FindFirstValue(AuthModule.ProviderClaim), "vk_mini_app", StringComparison.Ordinal)
            || !long.TryParse(expectedAppId, NumberStyles.None, CultureInfo.InvariantCulture, out var appId)
            || !long.TryParse(user.FindFirstValue(AuthModule.VkAppIdClaim), NumberStyles.None, CultureInfo.InvariantCulture, out var sessionAppId)
            || appId != sessionAppId
            || !long.TryParse(user.FindFirstValue(AuthModule.VkUserIdClaim), NumberStyles.None, CultureInfo.InvariantCulture, out var userId)
            || userId <= 0)
        {
            return false;
        }

        externalUserId = userId.ToString(CultureInfo.InvariantCulture);
        return true;
    }
}
