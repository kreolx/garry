using Hogsmeade.Server.Modules.Economy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Persistence.Stores;

public static class EconomyStoreRegistration
{
    public static IServiceCollection AddInMemoryEconomyStores(this IServiceCollection services)
    {
        services.TryAddSingleton<InMemoryEconomyDatabase>();
        services.TryAddSingleton<IEconomyStore, InMemoryEconomyStore>();
        services.TryAddSingleton<IPaymentStore, InMemoryPaymentStore>();
        services.TryAddSingleton<IAccountSettingsStore, InMemoryAccountSettingsStore>();
        return services;
    }

    public static IServiceCollection AddEconomyStores(this IServiceCollection services, IConfiguration configuration)
    {
        if (IsInMemory(configuration))
        {
            return services.AddInMemoryEconomyStores();
        }

        services.TryAddSingleton<IEconomyStore, EfEconomyStore>();
        services.TryAddSingleton<IPaymentStore, EfPaymentStore>();
        services.TryAddSingleton<IAccountSettingsStore, EfAccountSettingsStore>();
        return services;
    }

    public static bool IsInMemory(IConfiguration? configuration) =>
        string.Equals(configuration?["Persistence:Provider"], "InMemory", StringComparison.OrdinalIgnoreCase)
        || configuration?.GetValue("Persistence:UseInMemory", false) == true;

    internal static IEconomyStore CreateDefault(IServiceProvider serviceProvider) =>
        IsInMemory(serviceProvider.GetService<IConfiguration>())
            ? new InMemoryEconomyStore(
                serviceProvider.GetRequiredService<InMemoryEconomyDatabase>(),
                serviceProvider.GetService<IShopCatalog>(),
                serviceProvider.GetService<IOptionsMonitor<ManaOptions>>())
            : ActivatorUtilities.CreateInstance<EfEconomyStore>(serviceProvider);

    internal static IPaymentStore CreateDefaultPaymentStore(IServiceProvider serviceProvider) =>
        IsInMemory(serviceProvider.GetService<IConfiguration>())
            ? new InMemoryPaymentStore(serviceProvider.GetRequiredService<InMemoryEconomyDatabase>())
            : ActivatorUtilities.CreateInstance<EfPaymentStore>(serviceProvider);

    internal static IAccountSettingsStore CreateDefaultAccountSettingsStore(IServiceProvider serviceProvider) =>
        IsInMemory(serviceProvider.GetService<IConfiguration>())
            ? new InMemoryAccountSettingsStore(serviceProvider.GetRequiredService<InMemoryEconomyDatabase>())
            : ActivatorUtilities.CreateInstance<EfAccountSettingsStore>(serviceProvider);
}
