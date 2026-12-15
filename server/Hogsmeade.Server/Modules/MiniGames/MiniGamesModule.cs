using Hogsmeade.Server.Modules.MiniGames.Time;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hogsmeade.Server.Modules.MiniGames;

public interface IMiniGamesModule;

public static class MiniGamesModule
{
    public static IServiceCollection AddMiniGamesModule(this IServiceCollection services, IConfiguration? configuration = null)
    {
        if (configuration is not null)
        {
            services.Configure<MiniGamesOptions>(configuration.GetSection(MiniGamesOptions.SectionName));
        }
        else
        {
            services.Configure<MiniGamesOptions>(_ => { });
        }

        services.TryAddSingleton<IMiniGameClock, SystemMiniGameClock>();
        services.AddSingleton<IMiniGamesModule, MiniGamesModuleMarker>();
        services.AddSingleton<IMiniGameManager, MiniGameManager>();
        return services;
    }

    private sealed class MiniGamesModuleMarker : IMiniGamesModule;
}
