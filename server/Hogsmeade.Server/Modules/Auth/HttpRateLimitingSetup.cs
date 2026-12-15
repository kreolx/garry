using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Hogsmeade.Server.Modules.Auth;

public sealed class HttpRateLimitingOptions
{
    public bool? Enabled { get; set; }
    public int WindowSeconds { get; set; } = 60;
    public int AuthPermitLimit { get; set; } = 30;
    public int ApiPermitLimit { get; set; } = 300;
    public int PaymentCallbackPermitLimit { get; set; } = 120;
    public int IpCeilingMultiplier { get; set; } = 4;

    public bool IsEnabled(IConfiguration configuration)
    {
        if (Enabled.HasValue)
        {
            return Enabled.Value;
        }

        var loadProfile = configuration["HOGSMEADE_LOAD_SERVER_PROFILE"]
            ?? Environment.GetEnvironmentVariable("HOGSMEADE_LOAD_SERVER_PROFILE");
        return !string.Equals(loadProfile, "single-ip-load-profile", StringComparison.OrdinalIgnoreCase);
    }
}

public static class HttpRateLimitingSetup
{
    public static IServiceCollection AddHogsmeadeHttpRateLimiting(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.Configure<HttpRateLimitingOptions>(configuration.GetSection("RateLimiting"));
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>()
            .Configure<IConfiguration>((options, effectiveConfiguration) =>
            {
                var settings = effectiveConfiguration.GetSection("RateLimiting").Get<HttpRateLimitingOptions>() ?? new HttpRateLimitingOptions();
                ConfigureRateLimiter(options, settings, effectiveConfiguration);
            });

        return services;
    }

    public static IApplicationBuilder UseHogsmeadeHttpRateLimiting(this IApplicationBuilder app) =>
        app.UseRateLimiter();

    private static void ConfigureRateLimiter(
        RateLimiterOptions options,
        HttpRateLimitingOptions settings,
        IConfiguration configuration)
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = async (context, cancellationToken) =>
        {
            var response = context.HttpContext.Response;
            response.StatusCode = StatusCodes.Status429TooManyRequests;
            response.ContentType = "application/json";
            response.Headers.RetryAfter = Math.Max(1, settings.WindowSeconds).ToString(CultureInfo.InvariantCulture);
            await response.WriteAsync(
                JsonSerializer.Serialize(new
                {
                    error = "rate_limited",
                    message = "Too many requests. Please slow down and retry later.",
                }),
                cancellationToken);
        };

        if (!settings.IsEnabled(configuration))
        {
            return;
        }

        var window = TimeSpan.FromSeconds(Math.Clamp(settings.WindowSeconds, 5, 3600));
        var ipMultiplier = Math.Clamp(settings.IpCeilingMultiplier, 1, 100);

        var ipLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            var (category, permitLimit) = ResolveCategory(context, settings);
            if (category == RateLimitCategory.Bypass)
            {
                return RateLimitPartition.GetNoLimiter("non-api");
            }

            var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var effectiveLimit = category == RateLimitCategory.PaymentCallback
                ? permitLimit
                : (int)Math.Min(int.MaxValue, (long)permitLimit * ipMultiplier);

            return RateLimitPartition.GetSlidingWindowLimiter(
                $"{category}:ip:{ip}",
                _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = effectiveLimit,
                    Window = window,
                    SegmentsPerWindow = 6,
                    QueueLimit = 0,
                    AutoReplenishment = false,
                });
        });

        var accountLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            var (category, permitLimit) = ResolveCategory(context, settings);
            if (category is RateLimitCategory.PaymentCallback or RateLimitCategory.Bypass)
            {
                return RateLimitPartition.GetNoLimiter("no-account-tier");
            }

            var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var accountId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            var partitionKey = string.IsNullOrWhiteSpace(accountId)
                ? $"{category}:anon:{ip}"
                : $"{category}:acct:{ip}|{accountId}";

            return RateLimitPartition.GetSlidingWindowLimiter(
                partitionKey,
                _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = permitLimit,
                    Window = window,
                    SegmentsPerWindow = 6,
                    QueueLimit = 0,
                    AutoReplenishment = false,
                });
        });

        options.GlobalLimiter = PartitionedRateLimiter.CreateChained(ipLimiter, accountLimiter);
    }

    private static (RateLimitCategory Category, int PermitLimit) ResolveCategory(
        HttpContext context,
        HttpRateLimitingOptions settings)
    {
        var path = context.Request.Path;
        if (!path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            return (RateLimitCategory.Bypass, 0);
        }

        if (path.StartsWithSegments("/api/payments/callback", StringComparison.OrdinalIgnoreCase))
        {
            return (RateLimitCategory.PaymentCallback, Math.Max(1, settings.PaymentCallbackPermitLimit));
        }

        if (path.StartsWithSegments("/api/auth", StringComparison.OrdinalIgnoreCase))
        {
            return (RateLimitCategory.Auth, Math.Max(1, settings.AuthPermitLimit));
        }

        return (RateLimitCategory.Api, Math.Max(1, settings.ApiPermitLimit));
    }

    private enum RateLimitCategory
    {
        Bypass = 0,
        Auth = 1,
        Api = 2,
        PaymentCallback = 3,
    }
}
