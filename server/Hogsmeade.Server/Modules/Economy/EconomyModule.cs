using System.Security.Claims;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Economy;

public interface IEconomyModule;

public sealed class EconomyOptions
{
    public bool DevGrantEnabled { get; set; }
}

public static class EconomyModule
{
    public static IServiceCollection AddEconomyModule(this IServiceCollection services)
    {
        services.AddOptions<EconomyOptions>()
            .Configure<IConfiguration>((options, configuration) =>
            {
                options.DevGrantEnabled = configuration.GetValue("DevEconomy:GrantEnabled", false);
            });
        services.AddOptions<ManaOptions>()
            .Configure<IConfiguration>((options, configuration) =>
            {
                var raw = configuration["Mana:RegenerationPercentPerMinute"];
                if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)
                    || double.TryParse(raw, out value))
                {
                    options.RegenerationPercentPerMinute = value;
                }
            });
        services.AddSingleton<IOptionsChangeTokenSource<ManaOptions>>(sp =>
            new ConfigurationChangeTokenSource<ManaOptions>(sp.GetRequiredService<IConfiguration>()));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IShopCatalog, ServerShopCatalog>();
        services.TryAddSingleton<InMemoryEconomyDatabase>();
        services.TryAddSingleton<IEconomyStore>(sp => EconomyStoreRegistration.CreateDefault(sp));
        services.TryAddSingleton<IEconomyService, EconomyService>();
        services.TryAddSingleton<IAccountSettingsStore>(sp => EconomyStoreRegistration.CreateDefaultAccountSettingsStore(sp));
        services.TryAddSingleton<IAccountCosmeticsNotifier, AccountCosmeticsNotifier>();
        services.TryAddSingleton<IAccountManaNotifier, AccountManaNotifier>();
        services.TryAddSingleton<IAccountSettingsService, AccountSettingsService>();
        services.TryAddSingleton<IEconomyModule, EconomyModuleMarker>();
        return services;
    }

    public static IServiceCollection AddEconomyModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(configuration);
        return services.AddEconomyModule();
    }

    public static IEndpointRouteBuilder MapEconomyEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/economy").RequireAuthorization();

        group.MapGet("/catalog", async (IEconomyService economy, CancellationToken cancellationToken) =>
            Results.Ok(await economy.GetCatalogAsync(cancellationToken)));

        group.MapGet("/wallet", async (ClaimsPrincipal user, IEconomyService economy, CancellationToken cancellationToken) =>
        {
            if (!TryGetPlayerId(user, out var playerId))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await economy.GetWalletAsync(playerId, cancellationToken));
        });

        group.MapGet("/mana", async (ClaimsPrincipal user, IEconomyService economy, CancellationToken cancellationToken) =>
        {
            if (!TryGetPlayerId(user, out var playerId))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await economy.GetManaAsync(playerId, cancellationToken));
        });

        group.MapGet("/inventory", async (
            ClaimsPrincipal user,
            IEconomyService economy,
            IShopCatalog catalog,
            CancellationToken cancellationToken) =>
        {
            if (!TryGetPlayerId(user, out var playerId))
            {
                return Results.Unauthorized();
            }

            var inventory = await economy.GetInventoryAsync(playerId, cancellationToken);
            return Results.Ok(inventory
                .Where(x => x.Quantity > 0 && !(catalog.TryGet(x.ItemId, out var item) && item.Kind == ShopItemKind.Spell))
                .ToArray());
        });

        group.MapGet("/ledger", async (ClaimsPrincipal user, IEconomyService economy, int? limit, CancellationToken cancellationToken) =>
        {
            if (!TryGetPlayerId(user, out var playerId))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await economy.GetLedgerAsync(playerId, limit ?? 50, cancellationToken));
        });

        group.MapPost("/purchase", async (
            PurchaseRequestDto request,
            HttpContext context,
            ClaimsPrincipal user,
            IEconomyService economy,
            CancellationToken cancellationToken) =>
        {
            if (!TryGetPlayerId(user, out var playerId))
            {
                return Results.Unauthorized();
            }

            var idempotencyKey = ResolveIdempotencyKey(context, request.IdempotencyKey);
            var result = await economy.PurchaseAsync(playerId, request with { IdempotencyKey = idempotencyKey }, cancellationToken);
            return ToHttpResult(result, result.ErrorCode);
        });

        group.MapPost("/redeem", async (
            RedeemRequestDto request,
            HttpContext context,
            ClaimsPrincipal user,
            IEconomyService economy,
            CancellationToken cancellationToken) =>
        {
            if (!TryGetPlayerId(user, out var playerId))
            {
                return Results.Unauthorized();
            }

            var idempotencyKey = ResolveIdempotencyKey(context, request.IdempotencyKey);
            var result = await economy.RedeemAsync(playerId, request with { IdempotencyKey = idempotencyKey }, cancellationToken);
            return ToHttpResult(result, result.ErrorCode);
        });

        group.MapPost("/consume", async (
            ConsumeRequestDto request,
            HttpContext context,
            ClaimsPrincipal user,
            IEconomyService economy,
            CancellationToken cancellationToken) =>
        {
            if (!TryGetPlayerId(user, out var playerId))
            {
                return Results.Unauthorized();
            }

            var idempotencyKey = ResolveIdempotencyKey(context, request.IdempotencyKey);
            var result = await economy.ConsumeAsync(playerId, request with { IdempotencyKey = idempotencyKey }, cancellationToken);
            return ToHttpResult(result, result.ErrorCode);
        });

        group.MapPost("/dev/grant", async (
            DevGrantRequest request,
            HttpContext context,
            ClaimsPrincipal user,
            IEconomyService economy,
            IOptions<EconomyOptions> options,
            IHostEnvironment environment,
            CancellationToken cancellationToken) =>
        {
            if (!environment.IsDevelopment() || !options.Value.DevGrantEnabled)
            {
                return Results.NotFound();
            }

            if (!TryGetPlayerId(user, out var playerId))
            {
                return Results.Unauthorized();
            }

            var idempotencyKey = ResolveIdempotencyKey(context, request.IdempotencyKey);
            var result = await economy.GrantAsync(
                playerId,
                new GrantRequestDto(request.Galleons, request.Tickets, EconomyDomain.DevGrantReason, idempotencyKey),
                cancellationToken);

            return ToHttpResult(result, result.ErrorCode);
        });

        endpoints.MapAccountSettingsEndpoints();
        return endpoints;
    }

    public static IEndpointRouteBuilder MapAccountSettingsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/account").RequireAuthorization();

        group.MapGet("/settings", async (
            ClaimsPrincipal user,
            IAccountSettingsService settings,
            CancellationToken cancellationToken) =>
        {
            if (!TryGetPlayerId(user, out var playerId))
            {
                return Results.Unauthorized();
            }

            var result = await settings.GetAsync(playerId, cancellationToken);
            return ToHttpResult(result, result.ErrorCode);
        });

        group.MapPut("/settings", async (
            HttpContext context,
            ClaimsPrincipal user,
            IAccountSettingsService settings,
            CancellationToken cancellationToken) =>
        {
            if (!TryGetPlayerId(user, out var playerId))
            {
                return Results.Unauthorized();
            }

            if (context.Request.ContentLength > AccountSettingsService.MaxRequestBodyBytes)
            {
                return Results.Json(
                    new { success = false, errorCode = ErrorCode.PayloadTooLarge, message = "Settings payload is too large." },
                    statusCode: StatusCodes.Status413PayloadTooLarge);
            }

            UpdateAccountSettingsRequestDto? request;
            try
            {
                request = await context.Request.ReadFromJsonAsync<UpdateAccountSettingsRequestDto>(cancellationToken);
            }
            catch (Exception ex) when (ex is BadHttpRequestException or System.Text.Json.JsonException or NotSupportedException)
            {
                return Results.BadRequest(new { success = false, errorCode = ErrorCode.InvalidPayload, message = "Malformed settings JSON." });
            }

            if (request is null)
            {
                return Results.BadRequest(new { success = false, errorCode = ErrorCode.InvalidPayload, message = "Settings body is required." });
            }

            var result = await settings.UpdateAsync(playerId, request, cancellationToken);
            return ToHttpResult(result, result.ErrorCode);
        });

        return endpoints;
    }

    internal static bool TryGetPlayerId(ClaimsPrincipal user, out Guid playerId) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out playerId) && playerId != Guid.Empty;

    internal static string ResolveIdempotencyKey(HttpContext context, string? bodyKey) =>
        string.IsNullOrWhiteSpace(bodyKey) && context.Request.Headers.TryGetValue("Idempotency-Key", out var headerKey)
            ? headerKey.ToString()
            : bodyKey ?? string.Empty;

    internal static IResult ToHttpResult<T>(T result, ErrorCode errorCode) where T : class
    {
        var statusCode = errorCode switch
        {
            ErrorCode.Unspecified => StatusCodes.Status200OK,
            ErrorCode.Unauthenticated => StatusCodes.Status401Unauthorized,
            ErrorCode.PermissionDenied => StatusCodes.Status403Forbidden,
            ErrorCode.NotFound => StatusCodes.Status404NotFound,
            ErrorCode.InsufficientFunds => StatusCodes.Status402PaymentRequired,
            ErrorCode.IdempotencyConflict or ErrorCode.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        };

        return Results.Json(result, statusCode: statusCode);
    }

    private sealed class EconomyModuleMarker : IEconomyModule;

    private sealed record DevGrantRequest(long Galleons, long Tickets, string? IdempotencyKey);
}
