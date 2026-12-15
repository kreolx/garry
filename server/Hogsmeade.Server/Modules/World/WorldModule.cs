using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.World;

public interface IWorldModule;

public static class WorldModule
{
    public static IServiceCollection AddWorldModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<WorldOptions>(configuration.GetSection(WorldOptions.SectionName));
        services.AddSingleton<IWorldModule, WorldModuleMarker>();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IChunkGenerator, ChunkGenerator>();
        services.TryAddSingleton<IInstanceRegistry, InstanceRegistry>();

        if (configuration.GetValue($"{WorldOptions.SectionName}:EnableRedisCatalog", false))
        {
            services.TryAddSingleton<IWorldCatalog, RedisWorldCatalog>();
        }
        else
        {
            services.TryAddSingleton<IWorldCatalog, InMemoryWorldCatalog>();
        }

        services.TryAddSingleton<IWorldDirector>(sp => new WorldDirector(
            sp.GetRequiredService<IOptions<WorldOptions>>(),
            sp.GetRequiredService<IInstanceRegistry>(),
            sp.GetService<IWorldCatalog>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<ILogger<WorldDirector>>()));

        return services;
    }

    private sealed class WorldModuleMarker : IWorldModule;
}
