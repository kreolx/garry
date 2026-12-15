using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Auth;

public sealed class ForwardedHeadersSettings
{
    public bool Enabled { get; set; } = true;
    public int ForwardLimit { get; set; } = 2;
    public string[] KnownProxies { get; set; } = [];
    public string[] KnownNetworks { get; set; } = [];
}

public static class ForwardedHeadersSetup
{
    public static IServiceCollection AddHogsmeadeForwardedHeaders(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ForwardedHeadersSettings>(configuration.GetSection("ForwardedHeaders"));
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            var settings = configuration.GetSection("ForwardedHeaders").Get<ForwardedHeadersSettings>() ?? new ForwardedHeadersSettings();
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
            options.ForwardLimit = Math.Clamp(settings.ForwardLimit, 1, 5);

            // Keep loopback trusted for local proxies; never clear KnownProxies/KnownIPNetworks so
            // public clients connecting directly to Kestrel cannot spoof X-Forwarded-* headers.
            foreach (var proxy in settings.KnownProxies)
            {
                if (IPAddress.TryParse(proxy, out var ip))
                {
                    options.KnownProxies.Add(ip);
                }
            }

            foreach (var network in settings.KnownNetworks)
            {
                if (TryParseNetwork(network, out var ipNetwork))
                {
                    options.KnownIPNetworks.Add(ipNetwork);
                }
            }
        });

        return services;
    }

    public static IApplicationBuilder UseHogsmeadeForwardedHeaders(this IApplicationBuilder app)
    {
        var settings = app.ApplicationServices.GetRequiredService<IOptions<ForwardedHeadersSettings>>().Value;
        return settings.Enabled ? app.UseForwardedHeaders() : app;
    }

    private static bool TryParseNetwork(string? value, out System.Net.IPNetwork network)
    {
        network = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var parts = value.Trim().Split('/');
        if (parts.Length != 2
            || !IPAddress.TryParse(parts[0], out var prefix)
            || !int.TryParse(parts[1], out var prefixLength))
        {
            return false;
        }

        var maxPrefix = prefix.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (prefixLength < 0 || prefixLength > maxPrefix)
        {
            return false;
        }

        network = new System.Net.IPNetwork(prefix, prefixLength);
        return true;
    }
}
