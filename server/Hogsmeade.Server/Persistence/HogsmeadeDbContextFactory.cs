using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hogsmeade.Server.Persistence;

public sealed class HogsmeadeDbContextFactory : IDesignTimeDbContextFactory<HogsmeadeDbContext>
{
    private const string LocalDevelopmentConnectionString =
        "Host=localhost;Port=5432;Database=hogsmeade;Username=hogsmeade;Password=hogsmeade_dev_password";

    public HogsmeadeDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? LocalDevelopmentConnectionString;

        var options = new DbContextOptionsBuilder<HogsmeadeDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .Options;

        return new HogsmeadeDbContext(options);
    }
}
