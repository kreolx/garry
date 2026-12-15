using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Payments;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.Economy;

public sealed class ModuleRegistrationTests
{
    [Fact]
    public async Task Program_RegistersEconomyAndPaymentServices_WithInMemoryProvider()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Persistence:Provider"] = "InMemory",
                        ["MockPayments:Enabled"] = "true",
                        ["DevEconomy:GrantEnabled"] = "true",
                    });
                });
            });

        using var scope = factory.Services.CreateScope();
        var economy = scope.ServiceProvider.GetRequiredService<IEconomyService>();
        var payments = scope.ServiceProvider.GetRequiredService<IPaymentService>();
        var playerId = Guid.NewGuid();

        var wallet = await economy.GetWalletAsync(playerId);
        Assert.Equal(0L, wallet.Galleons);

        var order = (await payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_100", "prog-order-1"))).Order!;
        var completed = await payments.ProcessVerifiedCallbackAsync(
            "mock",
            new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency, playerId));

        Assert.True(completed.Success);
        Assert.Equal(100L, (await economy.GetWalletAsync(playerId)).Galleons);
    }
}
