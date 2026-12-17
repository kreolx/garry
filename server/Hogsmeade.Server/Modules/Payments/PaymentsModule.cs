using System.Security.Claims;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Payments.Providers;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Payments;

public interface IPaymentsModule;

public sealed class PaymentsOptions
{
    public bool MockEnabled { get; set; }
    public string? MockSharedSecret { get; set; }
}

public sealed class VkVotesOptions
{
    public bool Enabled { get; set; }
    public string? AppId { get; set; }
    public string? Secret { get; set; }
    public string? ItemPhotoUrl { get; set; }

    public bool HasOfficialConfiguration =>
        Enabled
        && !string.IsNullOrWhiteSpace(AppId)
        && !string.IsNullOrWhiteSpace(Secret);
}

public sealed class YooKassaOptions
{
    public const string DefaultBaseUrl = "https://api.yookassa.ru/v3";

    public bool Enabled { get; set; }
    public string? ShopId { get; set; }
    public string? SecretKey { get; set; }
    public string? ReturnUrl { get; set; }
    public string BaseUrl { get; set; } = DefaultBaseUrl;

    public bool HasOfficialConfiguration =>
        Enabled
        && !string.IsNullOrWhiteSpace(ShopId)
        && !string.IsNullOrWhiteSpace(SecretKey)
        && !string.IsNullOrWhiteSpace(ReturnUrl)
        && IsAbsoluteHttpUrl(ReturnUrl)
        && IsAbsoluteHttpUrl(BaseUrl);

    private static bool IsAbsoluteHttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}

public static class PaymentsModule
{
    public static IServiceCollection AddPaymentsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(configuration);
        services.AddHttpContextAccessor();
        services.Configure<PaymentsOptions>(options =>
        {
            options.MockEnabled = configuration.GetValue("MockPayments:Enabled", false);
            options.MockSharedSecret = configuration["MockPayments:SharedSecret"];
        });
        services.Configure<VkVotesOptions>(options =>
        {
            options.Enabled = configuration.GetValue("VkVotes:Enabled", false);
            options.AppId = configuration["VkVotes:AppId"];
            options.Secret = configuration["VkVotes:Secret"];
            options.ItemPhotoUrl = configuration["VkVotes:ItemPhotoUrl"];
        });
        services.Configure<YooKassaOptions>(options =>
        {
            var section = configuration.GetSection("YooKassa");
            options.Enabled = section.GetValue("Enabled", false);
            options.ShopId = section["ShopId"];
            options.SecretKey = section["SecretKey"];
            options.ReturnUrl = section["ReturnUrl"];
            options.BaseUrl = section["BaseUrl"] is { Length: > 0 } baseUrl ? baseUrl : YooKassaOptions.DefaultBaseUrl;
        });

        services.TryAddSingleton<InMemoryEconomyDatabase>();
        services.TryAddSingleton<IPaymentCatalog, ServerPaymentCatalog>();
        services.TryAddSingleton<IPaymentStore>(sp => EconomyStoreRegistration.CreateDefaultPaymentStore(sp));
        services.AddSingleton<IPaymentProvider, MockPaymentProvider>();
        services.AddSingleton<IPaymentProvider, VkVotesPaymentProvider>();
        services.AddSingleton<IPaymentProvider, YooKassaPaymentProvider>();
        services.AddHttpClient<IYooKassaApiClient, YooKassaApiClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
        });
        services.TryAddSingleton<IPaymentProviderResolver, PaymentProviderResolver>();
        services.TryAddSingleton<IPaymentService, PaymentService>();
        services.TryAddSingleton<VkVotesCallbackVerifier>();
        services.TryAddSingleton<IVkVotesCallbackVerifier>(sp => sp.GetRequiredService<VkVotesCallbackVerifier>());
        services.TryAddSingleton<IVkVotesOrderClient, VkVotesOrderClient>();
        services.TryAddSingleton<VkVotesNotificationHandler>();
        services.TryAddSingleton<IYooKassaNotificationVerifier, YooKassaNotificationVerifier>();
        services.TryAddSingleton<YooKassaNotificationHandler>();
        services.TryAddSingleton<IPaymentsModule, PaymentsModuleMarker>();
        services.AddHostedService<PaymentReconciliationService>();
        return services;
    }

    public static IEndpointRouteBuilder MapPaymentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/payments");

        group.MapGet("/packages", (IPaymentService payments) =>
            Results.Ok(payments.GetPackages())).RequireAuthorization();

        group.MapGet("/capabilities", (IOptions<VkVotesOptions> vkVotesOptions, IOptions<YooKassaOptions> yooKassaOptions) =>
            Results.Ok(new
            {
                vkVotesEnabled = vkVotesOptions.Value.HasOfficialConfiguration,
                vkVotesRequiresMiniApp = true,
                yookassaEnabled = yooKassaOptions.Value.HasOfficialConfiguration,
                yookassaRequiresStandalone = true,
            })).RequireAuthorization();

        group.MapPost("/orders", async (
            CreatePaymentOrderRequestDto request,
            HttpContext context,
            ClaimsPrincipal user,
            IPaymentService payments,
            CancellationToken cancellationToken) =>
        {
            if (!EconomyModule.TryGetPlayerId(user, out var playerId))
            {
                return Results.Unauthorized();
            }

            if (string.Equals(request.Provider?.Trim(), YooKassaPaymentProvider.ProviderName, StringComparison.OrdinalIgnoreCase)
                && YooKassaPaymentProvider.IsVkMiniAppSession(user))
            {
                var restricted = new PaymentOrderResultDto(
                    false,
                    PaymentErrorCode.ProviderRestricted,
                    null,
                    YooKassaPaymentProvider.MiniAppRestrictedMessage);
                return ToHttpResult(restricted, restricted.ErrorCode);
            }

            var idempotencyKey = EconomyModule.ResolveIdempotencyKey(context, request.IdempotencyKey);
            var result = await payments.CreateOrderAsync(playerId, request with { IdempotencyKey = idempotencyKey }, cancellationToken);
            if (!result.Success || result.Order is null)
            {
                return ToHttpResult(result, result.ErrorCode);
            }

            var statusCode = result.Order.IsReplay ? StatusCodes.Status200OK : StatusCodes.Status201Created;
            return Results.Json(result, statusCode: statusCode);
        }).RequireAuthorization();

        group.MapGet("/orders/{orderId:guid}", async (
            Guid orderId,
            ClaimsPrincipal user,
            IPaymentService payments,
            CancellationToken cancellationToken) =>
        {
            if (!EconomyModule.TryGetPlayerId(user, out var playerId))
            {
                return Results.Unauthorized();
            }

            var order = await payments.GetOrderAsync(playerId, orderId, cancellationToken);
            return order is null ? Results.NotFound() : Results.Ok(order);
        }).RequireAuthorization();

        group.MapPost("/orders/{orderId:guid}/mock-callback", async (
            Guid orderId,
            ClaimsPrincipal user,
            IPaymentService payments,
            IOptions<PaymentsOptions> options,
            IHostEnvironment environment,
            CancellationToken cancellationToken) =>
        {
            if (!environment.IsDevelopment() || !options.Value.MockEnabled)
            {
                return Results.NotFound();
            }

            if (!EconomyModule.TryGetPlayerId(user, out var playerId))
            {
                return Results.Unauthorized();
            }

            var order = await payments.GetOrderAsync(playerId, orderId, cancellationToken);
            if (order is null)
            {
                return Results.NotFound();
            }

            if (!string.Equals(order.Provider, MockPaymentProvider.ProviderName, StringComparison.Ordinal))
            {
                return Results.BadRequest(new { error = "Заказ не относится к mock-провайдеру." });
            }

            if (order.Status == PaymentOrderStatus.Completed && order.ProviderPaymentId is not null)
            {
                var replay = await payments.ProcessVerifiedCallbackAsync(
                    MockPaymentProvider.ProviderName,
                    new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId, order.AmountMinorUnits, order.Currency, playerId),
                    cancellationToken);
                return ToHttpResult(replay, replay.ErrorCode);
            }

            if (order.Status != PaymentOrderStatus.Pending || order.ProviderPaymentId is null)
            {
                return Results.Conflict(new { error = "Mock-заказ не ожидает подтверждения." });
            }

            var result = await payments.ProcessVerifiedCallbackAsync(
                MockPaymentProvider.ProviderName,
                new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId, order.AmountMinorUnits, order.Currency, playerId),
                cancellationToken);
            return ToHttpResult(result, result.ErrorCode);
        }).RequireAuthorization();

        group.MapPost("/callback/{provider}", async (
            string provider,
            HttpContext context,
            IPaymentService payments,
            VkVotesNotificationHandler vkVotesHandler,
            YooKassaNotificationHandler yooKassaHandler,
            CancellationToken cancellationToken) =>
        {
            if (string.Equals(provider, VkVotesPaymentProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
            {
                var vkResult = await vkVotesHandler.HandleAsync(context, cancellationToken);
                return Results.Json(vkResult.Payload, vkVotesHandler.SerializerOptions, statusCode: vkResult.StatusCode);
            }

            if (string.Equals(provider, YooKassaPaymentProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
            {
                return await yooKassaHandler.HandleAsync(context, cancellationToken);
            }

            var result = await payments.HandleCallbackAsync(provider, context, cancellationToken);
            return ToHttpResult(result, result.ErrorCode);
        }).AllowAnonymous();

        return endpoints;
    }

    private static IResult ToHttpResult<T>(T result, PaymentErrorCode errorCode) where T : class
    {
        var statusCode = errorCode switch
        {
            PaymentErrorCode.None => StatusCodes.Status200OK,
            PaymentErrorCode.InvalidUser or PaymentErrorCode.ProviderRestricted => StatusCodes.Status403Forbidden,
            PaymentErrorCode.OrderNotFound => StatusCodes.Status404NotFound,
            PaymentErrorCode.IdempotencyConflict or PaymentErrorCode.OrderNotPayable or PaymentErrorCode.ProviderMismatch => StatusCodes.Status409Conflict,
            PaymentErrorCode.ProviderNotConfigured => StatusCodes.Status503ServiceUnavailable,
            PaymentErrorCode.ProviderUnavailable => StatusCodes.Status502BadGateway,
            PaymentErrorCode.ProviderUnsupported => StatusCodes.Status501NotImplemented,
            PaymentErrorCode.Overflow => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        };

        return Results.Json(result, statusCode: statusCode);
    }

    private sealed class PaymentsModuleMarker : IPaymentsModule;
}
