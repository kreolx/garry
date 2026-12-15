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

        services.TryAddSingleton<InMemoryEconomyDatabase>();
        services.TryAddSingleton<IPaymentCatalog, ServerPaymentCatalog>();
        services.TryAddSingleton<IPaymentStore>(sp => EconomyStoreRegistration.CreateDefaultPaymentStore(sp));
        services.AddSingleton<IPaymentProvider, MockPaymentProvider>();
        services.AddSingleton<IPaymentProvider, VkVotesPaymentProvider>();
        services.TryAddSingleton<IPaymentProviderResolver, PaymentProviderResolver>();
        services.TryAddSingleton<IPaymentService, PaymentService>();
        services.TryAddSingleton<VkVotesCallbackVerifier>();
        services.TryAddSingleton<IVkVotesCallbackVerifier>(sp => sp.GetRequiredService<VkVotesCallbackVerifier>());
        services.TryAddSingleton<IVkVotesOrderClient, VkVotesOrderClient>();
        services.TryAddSingleton<VkVotesNotificationHandler>();
        services.TryAddSingleton<IPaymentsModule, PaymentsModuleMarker>();
        return services;
    }

    public static IEndpointRouteBuilder MapPaymentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/payments");

        group.MapGet("/packages", (IPaymentService payments) =>
            Results.Ok(payments.GetPackages())).RequireAuthorization();

        group.MapGet("/capabilities", (IOptions<VkVotesOptions> vkVotesOptions) =>
            Results.Ok(new
            {
                vkVotesEnabled = vkVotesOptions.Value.HasOfficialConfiguration,
                vkVotesRequiresMiniApp = true,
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
                return Results.BadRequest(new { error = "Order does not belong to the mock provider." });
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
                return Results.Conflict(new { error = "Mock order is not pending confirmation." });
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
            CancellationToken cancellationToken) =>
        {
            if (string.Equals(provider, VkVotesPaymentProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
            {
                var vkResult = await vkVotesHandler.HandleAsync(context, cancellationToken);
                return Results.Json(vkResult.Payload, vkVotesHandler.SerializerOptions, statusCode: vkResult.StatusCode);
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
            PaymentErrorCode.InvalidUser => StatusCodes.Status403Forbidden,
            PaymentErrorCode.OrderNotFound => StatusCodes.Status404NotFound,
            PaymentErrorCode.IdempotencyConflict or PaymentErrorCode.OrderNotPayable or PaymentErrorCode.ProviderMismatch => StatusCodes.Status409Conflict,
            PaymentErrorCode.ProviderNotConfigured => StatusCodes.Status503ServiceUnavailable,
            PaymentErrorCode.ProviderUnsupported => StatusCodes.Status501NotImplemented,
            PaymentErrorCode.Overflow => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        };

        return Results.Json(result, statusCode: statusCode);
    }

    private sealed class PaymentsModuleMarker : IPaymentsModule;
}
