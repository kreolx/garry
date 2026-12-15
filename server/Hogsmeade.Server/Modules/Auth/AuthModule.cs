using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Auth;

public interface IAuthModule;

public static class AuthModule
{
    public const string SessionCookieName = "hogsmeade_session";
    public const string VkUserIdClaim = "vk_user_id";
    public const string VkAppIdClaim = "vk_app_id";
    public const string ProviderClaim = "provider";

    private static readonly HashSet<string> DefaultVkFrameOrigins = new(StringComparer.OrdinalIgnoreCase)
    {
        "https://vk.com",
        "https://vk.ru",
        "https://m.vk.com",
        "https://m.vk.ru",
        "https://web.vk.me",
        "https://vk.me",
    };

    public static IServiceCollection AddAuthModule(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddSingleton<IAuthModule, AuthModuleMarker>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddDataProtection();

        services.Configure<VkIdOptions>(configuration.GetSection("VkId"));
        services.Configure<VkMiniAppOptions>(configuration.GetSection("VkMiniApp"));

        services.TryAddSingleton<InMemoryEconomyDatabase>();
        services.TryAddSingleton<IAccountStore>(sp =>
            EconomyStoreRegistration.IsInMemory(sp.GetService<IConfiguration>())
                ? new InMemoryAccountStore(sp.GetRequiredService<InMemoryEconomyDatabase>())
                : ActivatorUtilities.CreateInstance<EfAccountStore>(sp));

        services.TryAddSingleton<VkIdCorrelationStore>();
        services.TryAddSingleton<VkLaunchParamsVerifier>();
        services.AddHttpClient<VkIdOAuthClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
        });

        var miniAppEnabled = configuration.GetValue("VkMiniApp:Enabled", false);
        services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = SessionCookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = !environment.IsDevelopment() && miniAppEnabled
                    ? SameSiteMode.None
                    : SameSiteMode.Lax;
                options.Cookie.SecurePolicy = environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                options.ExpireTimeSpan = TimeSpan.FromDays(7);
                options.SlidingExpiration = true;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnValidatePrincipal = context =>
                {
                    if (IsWebSocketPath(context.HttpContext.Request)
                        && !IsAllowedWebSocketOrigin(context.HttpContext, configuration, environment, miniAppEnabled))
                    {
                        context.RejectPrincipal();
                    }

                    return Task.CompletedTask;
                };
            });

        return services;
    }

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/auth");

        group.MapGet("/config", (
            IOptions<VkIdOptions> vkIdOptions,
            IOptions<VkMiniAppOptions> miniAppOptions,
            IConfiguration configuration,
            IHostEnvironment environment) =>
        {
            var devAuthEnabled = environment.IsDevelopment() && configuration.GetValue("DevAuth:Enabled", false);
            return Results.Ok(new
            {
                vkIdEnabled = vkIdOptions.Value.IsConfigured(environment),
                vkMiniAppEnabled = miniAppOptions.Value.IsConfigured,
                devAuthEnabled,
            });
        }).AllowAnonymous();

        group.MapGet("/vk/login", (
            string? returnTo,
            HttpContext context,
            IOptions<VkIdOptions> vkIdOptions,
            IHostEnvironment environment,
            VkIdCorrelationStore correlationStore,
            VkIdOAuthClient oauthClient) =>
        {
            var options = vkIdOptions.Value;
            if (!options.IsConfigured(environment))
            {
                return Results.NotFound();
            }

            var state = CreateRandomToken();
            var nonce = CreateRandomToken();
            var codeVerifier = CreateRandomToken();
            var codeChallenge = Base64UrlCodec.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));

            correlationStore.Issue(context, new VkIdCorrelation(
                state,
                nonce,
                codeVerifier,
                options.RedirectUri!,
                SanitizeReturnTo(returnTo),
                DateTimeOffset.UtcNow));

            return Results.Redirect(oauthClient.BuildAuthorizationUri(state, codeChallenge).ToString());
        }).AllowAnonymous();

        group.MapGet("/vk/callback", async (
            HttpContext context,
            IOptions<VkIdOptions> vkIdOptions,
            IHostEnvironment environment,
            VkIdCorrelationStore correlationStore,
            VkIdOAuthClient oauthClient,
            IAccountStore accountStore,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var options = vkIdOptions.Value;
            if (!options.IsConfigured(environment))
            {
                return Results.NotFound();
            }

            var correlation = correlationStore.ReadAndDelete(context);
            if (correlation is null)
            {
                return Results.Redirect("/?authError=vk_state");
            }

            if (context.Request.Query.ContainsKey("error"))
            {
                return Results.Redirect("/?authError=vk_denied");
            }

            if (!TryReadCallbackParameters(context.Request.Query, out var code, out var state, out var deviceId)
                || string.IsNullOrWhiteSpace(code)
                || string.IsNullOrWhiteSpace(deviceId)
                || !VkIdCorrelationStore.FixedTimeEquals(correlation.State, state))
            {
                return Results.Redirect("/?authError=vk_state");
            }

            try
            {
                var token = await oauthClient.ExchangeCodeAsync(code, correlation.CodeVerifier, deviceId, state!, cancellationToken);
                var profile = await oauthClient.GetUserInfoAsync(token.AccessToken, cancellationToken);
                if (token.UserId is { } tokenUserId && tokenUserId != profile.UserId)
                {
                    return Results.Redirect("/?authError=vk_profile");
                }

                var account = await accountStore.ResolveExternalAccountAsync(
                    "vkid",
                    profile.UserId.ToString(CultureInfo.InvariantCulture),
                    profile.DisplayName,
                    cancellationToken);

                await SignInAsync(context, account.Id, account.DisplayName, "vkid", profile.UserId.ToString(CultureInfo.InvariantCulture), null);
                return Results.Redirect(SanitizeReturnTo(correlation.ReturnTo));
            }
            catch (VkIdOAuthException ex)
            {
                loggerFactory.CreateLogger("Hogsmeade.Server.Modules.Auth.VkId")
                    .LogWarning("VK ID authentication failed with code {ErrorCode}.", ex.SafeCode);
                return Results.Redirect("/?authError=vk_exchange");
            }
            catch (HttpRequestException)
            {
                loggerFactory.CreateLogger("Hogsmeade.Server.Modules.Auth.VkId")
                    .LogWarning("VK ID authentication failed due to an upstream HTTP error.");
                return Results.Redirect("/?authError=vk_unavailable");
            }
        }).AllowAnonymous();

        group.MapPost("/vk-mini-app/session", async (
            VkMiniAppSessionRequest request,
            HttpContext context,
            IOptions<VkMiniAppOptions> miniAppOptions,
            VkLaunchParamsVerifier launchParamsVerifier,
            IAccountStore accountStore,
            CancellationToken cancellationToken) =>
        {
            var options = miniAppOptions.Value;
            if (!options.IsConfigured)
            {
                return Results.NotFound();
            }

            var verification = launchParamsVerifier.Verify(
                request.LaunchParams,
                options.AppId!,
                options.Secret!,
                TimeSpan.FromHours(Math.Clamp(options.LaunchParamsMaxAgeHours, 1, 168)));
            if (!verification.IsValid || verification.UserId is null)
            {
                return Results.BadRequest(new { error = "invalid_launch_params", message = verification.ErrorMessage });
            }

            var externalId = verification.UserId.Value.ToString(CultureInfo.InvariantCulture);
            var account = await accountStore.ResolveExternalAccountAsync("vk_mini_app", externalId, null, cancellationToken);
            await SignInAsync(context, account.Id, account.DisplayName, "vk_mini_app", externalId, verification.AppId?.ToString(CultureInfo.InvariantCulture));

            return Results.Ok(new { accountId = account.Id, displayName = account.DisplayName });
        }).AllowAnonymous();

        group.MapGet("/session", (ClaimsPrincipal user) =>
        {
            if (user.Identity?.IsAuthenticated != true)
            {
                return Results.Unauthorized();
            }

            return Results.Ok(new
            {
                accountId = user.FindFirstValue(ClaimTypes.NameIdentifier),
                displayName = user.Identity.Name,
                provider = user.FindFirstValue(ProviderClaim),
                vkMiniApp = string.Equals(user.FindFirstValue(ProviderClaim), "vk_mini_app", StringComparison.Ordinal),
            });
        });

        group.MapPost("/dev-login", async (
            DevLoginRequest request,
            HttpContext context,
            IConfiguration configuration,
            IHostEnvironment environment,
            IAccountStore accountStore,
            CancellationToken cancellationToken) =>
        {
            var enabled = configuration.GetValue("DevAuth:Enabled", false);
            if (!enabled || !environment.IsDevelopment())
            {
                return Results.NotFound();
            }

            var displayName = SanitizeDevDisplayName(request.DisplayName);
            var externalId = displayName.ToUpperInvariant();
            var account = await accountStore.ResolveExternalAccountAsync("dev", externalId, displayName, cancellationToken);

            await SignInAsync(context, account.Id, account.DisplayName, "dev", null, null);
            return Results.Ok(new { accountId = account.Id, displayName = account.DisplayName });
        }).AllowAnonymous();

        group.MapPost("/logout", async (
            HttpContext context,
            IConfiguration configuration,
            IHostEnvironment environment,
            IOptions<VkMiniAppOptions> miniAppOptions) =>
        {
            if (!IsAllowedStateChangingOrigin(context, configuration, environment, miniAppOptions.Value.IsConfigured))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        }).AllowAnonymous();

        return endpoints;
    }

    internal static string SanitizeDevDisplayName(string? displayName)
    {
        var trimmed = displayName?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "DevWizard";
        }

        var collapsed = string.Join(' ', trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= 64 ? collapsed : collapsed[..64];
    }

    internal static string SanitizeReturnTo(string? returnTo)
    {
        if (string.IsNullOrWhiteSpace(returnTo)
            || returnTo.Length > 256
            || returnTo[0] != '/'
            || returnTo.StartsWith("//", StringComparison.Ordinal)
            || returnTo.StartsWith("/\\", StringComparison.Ordinal)
            || returnTo.Contains('\\')
            || returnTo.Contains('\r')
            || returnTo.Contains('\n'))
        {
            return "/";
        }

        return returnTo;
    }

    private static string CreateRandomToken() => Base64UrlCodec.Encode(RandomNumberGenerator.GetBytes(32));

    private static bool TryReadCallbackParameters(
        IQueryCollection query,
        out string? code,
        out string? state,
        out string? deviceId)
    {
        code = null;
        state = null;
        deviceId = null;
        if (!TryGetSingleQueryValue(query, "code", out code)
            || !TryGetSingleQueryValue(query, "state", out state)
            || !TryGetSingleQueryValue(query, "device_id", out deviceId)
            || !TryGetSingleQueryValue(query, "payload", out var payload))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(code))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(payload) || payload.Length > 4096)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (root.TryGetProperty("type", out var typeElement)
                && typeElement.ValueKind == JsonValueKind.String
                && !string.Equals(typeElement.GetString(), "code_v2", StringComparison.Ordinal))
            {
                return false;
            }

            code = root.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String
                ? codeElement.GetString()
                : null;
            state = root.TryGetProperty("state", out var stateElement) && stateElement.ValueKind == JsonValueKind.String
                ? stateElement.GetString()
                : null;
            deviceId = root.TryGetProperty("device_id", out var deviceElement) && deviceElement.ValueKind == JsonValueKind.String
                ? deviceElement.GetString()
                : null;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetSingleQueryValue(IQueryCollection query, string key, out string? value)
    {
        value = null;
        if (!query.TryGetValue(key, out var values))
        {
            return true;
        }

        if (values.Count != 1)
        {
            return false;
        }

        value = values[0];
        return true;
    }

    private static Task SignInAsync(
        HttpContext context,
        Guid accountId,
        string displayName,
        string provider,
        string? vkUserId,
        string? vkAppId)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, accountId.ToString("D")),
            new(ClaimTypes.Name, displayName),
            new(ProviderClaim, provider),
        };
        if (!string.IsNullOrWhiteSpace(vkUserId))
        {
            claims.Add(new Claim(VkUserIdClaim, vkUserId));
        }
        if (!string.IsNullOrWhiteSpace(vkAppId))
        {
            claims.Add(new Claim(VkAppIdClaim, vkAppId));
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        return context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
    }

    private static bool IsWebSocketPath(HttpRequest request) =>
        request.Path.Equals("/ws", StringComparison.OrdinalIgnoreCase);

    private static bool IsAllowedWebSocketOrigin(
        HttpContext context,
        IConfiguration configuration,
        IHostEnvironment environment,
        bool miniAppEnabled) =>
        IsAllowedOrigin(context, configuration, environment, miniAppEnabled);

    private static bool IsAllowedStateChangingOrigin(
        HttpContext context,
        IConfiguration configuration,
        IHostEnvironment environment,
        bool miniAppEnabled)
    {
        var fetchSite = context.Request.Headers["Sec-Fetch-Site"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(fetchSite))
        {
            if (string.Equals(fetchSite, "same-origin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fetchSite, "none", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return IsAllowedOrigin(context, configuration, environment, miniAppEnabled, allowMissingOrigin: false);
        }

        return IsAllowedOrigin(context, configuration, environment, miniAppEnabled);
    }

    private static bool IsAllowedOrigin(
        HttpContext context,
        IConfiguration configuration,
        IHostEnvironment environment,
        bool miniAppEnabled,
        bool allowMissingOrigin = true)
    {
        var origin = context.Request.Headers.Origin.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(origin))
        {
            return allowMissingOrigin;
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri))
        {
            return false;
        }

        var originAuthority = originUri.GetLeftPart(UriPartial.Authority);
        var selfOrigin = $"{context.Request.Scheme}://{context.Request.Host}";
        if (string.Equals(originAuthority, selfOrigin, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (environment.IsDevelopment()
            && (string.Equals(originUri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
                || string.Equals(originUri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (miniAppEnabled)
        {
            if (DefaultVkFrameOrigins.Contains(originAuthority))
            {
                return true;
            }

            var extraOrigins = configuration.GetSection("VkMiniApp:AllowedOrigins").Get<string[]>() ?? [];
            if (extraOrigins.Contains(originAuthority, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record DevLoginRequest(string? DisplayName);
    private sealed record VkMiniAppSessionRequest(string? LaunchParams);
    private sealed class AuthModuleMarker : IAuthModule;
}
