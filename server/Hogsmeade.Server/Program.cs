using System.Net.WebSockets;
using System.Text;
using Hogsmeade.Server.Modules.Auth;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.MiniGames;
using Hogsmeade.Server.Modules.Notifications;
using Hogsmeade.Server.Modules.Payments;
using Hogsmeade.Server.Modules.Profile;
using Hogsmeade.Server.Modules.Progression;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Server.Persistence;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

if (args.Contains("--export-custom-map", StringComparer.Ordinal))
{
    var exportBuilder = WebApplication.CreateBuilder(Array.Empty<string>());
    var seed = exportBuilder.Configuration.GetValue<long>("World:WorldSeed", 20261214L);
    var version = exportBuilder.Configuration.GetValue<uint>("World:GeneratorVersion", 1u);
    var flagIndex = Array.IndexOf(args, "--export-custom-map");
    var path = flagIndex >= 0 && flagIndex + 1 < args.Length && !args[flagIndex + 1].StartsWith("--")
        ? args[flagIndex + 1]
        : Path.Combine("server", "Hogsmeade.Server", "World", "custom-map.json");
    var map = ProceduralMapExporter.Export(seed, version);
    var json = ProceduralMapExporter.Serialize(map);
    var fullPath = Path.GetFullPath(path);
    Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
    File.WriteAllText(fullPath, json, new UTF8Encoding(false));
    Console.WriteLine($"Exported procedural map ({map.Chunks.Count} chunks) to {fullPath}");
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddPersistence(builder.Configuration);
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
{
    var options = ConfigurationOptions.Parse(builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379");
    options.AbortOnConnectFail = false;
    return ConnectionMultiplexer.Connect(options);
});
builder.Services.AddHogsmeadeForwardedHeaders(builder.Configuration);
builder.Services.AddAuthModule(builder.Configuration, builder.Environment);
builder.Services.AddHogsmeadeHttpRateLimiting(builder.Configuration, builder.Environment);
builder.Services.AddAuthorization();
builder.Services.AddWorldModule(builder.Configuration);
builder.Services.AddProgressionModule(builder.Configuration);
builder.Services.AddRealtimeModule(builder.Configuration);
builder.Services.AddEconomyModule(builder.Configuration);
builder.Services.AddPlayerProfileModule();
builder.Services.AddPaymentsModule(builder.Configuration);
builder.Services.AddNotificationsModule(builder.Configuration);
builder.Services.AddMiniGamesModule(builder.Configuration);
builder.Services.AddHogsmeadeObservability(builder.Configuration);

var app = builder.Build();

var effectivePostgresConnectionString = app.Configuration.GetConnectionString("Postgres");
if (!app.Environment.IsDevelopment()
    && !EconomyStoreRegistration.IsInMemory(app.Configuration)
    && !string.IsNullOrWhiteSpace(effectivePostgresConnectionString)
    && effectivePostgresConnectionString.Contains("hogsmeade_dev_password", StringComparison.OrdinalIgnoreCase))
{
    throw new InvalidOperationException(
        "Production requires a non-default POSTGRES_PASSWORD; the development password 'hogsmeade_dev_password' is forbidden.");
}

app.UseHogsmeadeForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(10),
    AllowedOrigins = { },
});
app.UseAuthentication();
app.UseHogsmeadeStateChangingOriginGuard();
app.UseHogsmeadeHttpRateLimiting();
app.UseAuthorization();

app.MapGet("/", () => Results.Ok(new { name = "Hogsmeade Server", stage = "realtime" }));
app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }));
app.MapGet("/health/ready", async (HogsmeadeDbContext db, CancellationToken cancellationToken) =>
{
    var canConnect = await db.Database.CanConnectAsync(cancellationToken);
    return canConnect ? Results.Ok(new { status = "ready" }) : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
});

app.MapAuthEndpoints();
app.MapEconomyEndpoints();
app.MapPlayerProfileEndpoints();
app.MapPaymentEndpoints();
app.MapRealtimeEndpoints();
app.MapHogsmeadeObservabilityEndpoints();
app.MapWorldMapEndpoints();

app.Run();

public partial class Program;
