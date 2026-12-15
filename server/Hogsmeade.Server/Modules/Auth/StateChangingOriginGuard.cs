using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Auth;

public sealed class StateChangingOriginGuardMiddleware(
    RequestDelegate next,
    IConfiguration configuration,
    IHostEnvironment environment,
    IOptions<VkMiniAppOptions> miniAppOptions)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (RequiresOriginValidation(context.Request)
            && !OriginPolicy.IsAllowedStateChangingOrigin(context, configuration, environment, miniAppOptions.Value.IsConfigured))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                JsonSerializer.Serialize(new
                {
                    error = "forbidden",
                    message = "Cross-site request blocked.",
                }),
                context.RequestAborted).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    internal static bool RequiresOriginValidation(HttpRequest request)
    {
        if (!HttpMethods.IsPost(request.Method)
            && !HttpMethods.IsPut(request.Method)
            && !HttpMethods.IsPatch(request.Method)
            && !HttpMethods.IsDelete(request.Method))
        {
            return false;
        }

        var path = request.Path;
        return path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWithSegments("/api/payments/callback", StringComparison.OrdinalIgnoreCase);
    }
}

public static class StateChangingOriginGuardExtensions
{
    public static IApplicationBuilder UseHogsmeadeStateChangingOriginGuard(this IApplicationBuilder app) =>
        app.UseMiddleware<StateChangingOriginGuardMiddleware>();
}

internal static class OriginPolicy
{
    private static readonly HashSet<string> DefaultVkFrameOrigins = new(StringComparer.OrdinalIgnoreCase)
    {
        "https://vk.com",
        "https://vk.ru",
        "https://m.vk.com",
        "https://m.vk.ru",
        "https://web.vk.me",
        "https://vk.me",
    };

    internal static bool IsAllowedStateChangingOrigin(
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

    internal static bool IsAllowedOrigin(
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
}
