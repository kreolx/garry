using Hogsmeade.Server.Modules.Duels;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hogsmeade.Server.Modules.Realtime;

public interface IRealtimeModule;

public static class RealtimeModule
{
    public static IServiceCollection AddRealtimeModule(this IServiceCollection services, IConfiguration? configuration = null)
    {
        if (configuration is not null)
        {
            services.Configure<RealtimeOptions>(configuration.GetSection(RealtimeOptions.SectionName));
            services.Configure<BotHostPresenceOptions>(configuration.GetSection(BotHostPresenceOptions.SectionName));
            LockOrderGuard.IsEnabled = configuration.GetValue("Realtime:EnableLockOrderGuard", false);
        }
        else
        {
            services.Configure<RealtimeOptions>(_ => { });
            services.Configure<BotHostPresenceOptions>(_ => { });
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<SimulationClock>();
        services.TryAddSingleton<RealtimeRateLimiters>();
        services.TryAddSingleton<RealtimeConnectionManager>();
        services.TryAddSingleton<WorldChunkCache>();
        services.TryAddSingleton<IDuelRatingStore>(sp =>
        {
            var cfg = configuration ?? sp.GetService<IConfiguration>();
            return EconomyStoreRegistration.IsInMemory(cfg)
                ? new InMemoryDuelRatingStore()
                : ActivatorUtilities.CreateInstance<EfDuelRatingStore>(sp);
        });
        services.TryAddSingleton<DuelService>(sp => new DuelService(sp.GetRequiredService<IDuelRatingStore>()));
        services.TryAddSingleton<RealtimeCommandProcessor>();
        services.TryAddSingleton<RealtimeConnectionHandler>();
        services.TryAddSingleton<SimulationBackgroundService>();
        services.AddHostedService(sp => sp.GetRequiredService<SimulationBackgroundService>());
        services.AddSingleton<IRealtimeModule, RealtimeModuleMarker>();
        return services;
    }

    public static IEndpointRouteBuilder MapRealtimeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.Map("/ws", (HttpContext context, RealtimeConnectionHandler handler) => handler.HandleAsync(context))
            .AllowAnonymous();
        endpoints.MapPost("/internal/bot-host/presence", BotHostPresenceEndpoint.HandleAsync);
        return endpoints;
    }

    private sealed class RealtimeModuleMarker : IRealtimeModule;
}
