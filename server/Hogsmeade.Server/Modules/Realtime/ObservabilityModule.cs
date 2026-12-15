using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Hogsmeade.Server.Modules.Realtime;

public static class ObservabilityModule
{
    public static IServiceCollection AddHogsmeadeObservability(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ObservabilityOptions>(configuration.GetSection(ObservabilityOptions.SectionName));
        services.AddSingleton<RealtimeMetrics>();

        var options = configuration.GetSection(ObservabilityOptions.SectionName).Get<ObservabilityOptions>() ?? new ObservabilityOptions();
        if (!options.Enabled)
        {
            return services;
        }

        var otel = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("Hogsmeade.Server"));

        otel.WithMetrics(metrics =>
        {
            metrics.AddMeter(RealtimeMetrics.MeterName);
            if (options.RuntimeInstrumentationEnabled)
            {
                metrics.AddRuntimeInstrumentation();
            }

            if (options.AspNetCoreInstrumentationEnabled)
            {
                metrics.AddAspNetCoreInstrumentation();
            }

            if (options.HttpInstrumentationEnabled)
            {
                metrics.AddHttpClientInstrumentation();
            }

            if (options.PrometheusEnabled)
            {
                metrics.AddPrometheusExporter();
            }
        });

        if (options.AspNetCoreInstrumentationEnabled)
        {
            otel.WithTracing(tracing =>
            {
                tracing.AddAspNetCoreInstrumentation(traceOptions =>
                {
                    traceOptions.Filter = context =>
                        !context.Request.Path.StartsWithSegments("/health")
                        && !context.Request.Path.StartsWithSegments(options.PrometheusPath);
                });
            });
        }

        return services;
    }

    public static IEndpointRouteBuilder MapHogsmeadeObservabilityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        using var scope = endpoints.ServiceProvider.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<ObservabilityOptions>>().Value;
        if (options.Enabled && options.PrometheusEnabled)
        {
            endpoints.MapPrometheusScrapingEndpoint(options.PrometheusPath).AllowAnonymous();
        }

        return endpoints;
    }
}
