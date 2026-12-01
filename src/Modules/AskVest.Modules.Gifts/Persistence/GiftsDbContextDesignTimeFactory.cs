using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AskVest.Modules.Gifts.Persistence;

public sealed class GiftsDbContextDesignTimeFactory : IDesignTimeDbContextFactory<GiftsDbContext>
{
    public GiftsDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ASKVEST_MIGRATOR_CONNECTION")
            ?? throw new InvalidOperationException("ASKVEST_MIGRATOR_CONNECTION is required to scaffold migrations.");

        return new GiftsDbContext(GiftsDbContextOptions.Create(connectionString));
    }
}
