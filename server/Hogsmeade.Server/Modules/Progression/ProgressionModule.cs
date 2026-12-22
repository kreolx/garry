using Hogsmeade.Server.Persistence.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hogsmeade.Server.Modules.Progression;

public static class ProgressionModule
{
    public static IServiceCollection AddProgressionModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton<InMemoryEconomyDatabase>();
        services.TryAddSingleton<IProgressionStore>(sp =>
        {
            var currentConfiguration = sp.GetService<IConfiguration>() ?? configuration;
            return EconomyStoreRegistration.IsInMemory(currentConfiguration)
                ? new InMemoryProgressionStore(
                    sp.GetRequiredService<InMemoryEconomyDatabase>(),
                    sp.GetService<TimeProvider>())
                : ActivatorUtilities.CreateInstance<EfProgressionStore>(sp);
        });
        services.TryAddSingleton<IProgressionService, ProgressionService>();
        return services;
    }
}
