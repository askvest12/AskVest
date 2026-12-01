using AskVest.Modules.Gifts.Configuration;
using AskVest.Modules.Gifts.Persistence;
using AskVest.Modules.Gifts.Services;
using AskVest.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Gifts;

public static class GiftsModuleExtensions
{
    public static IServiceCollection AddGiftsModule(
        this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Gifts")
            ?? configuration.GetConnectionString("Platform")
            ?? throw new InvalidOperationException("ConnectionStrings:Gifts or ConnectionStrings:Platform is required.");

        services.AddDbContext<GiftsDbContext>((IServiceProvider provider, DbContextOptionsBuilder optionsBuilder) =>
        {
            var platformOptions = provider.GetRequiredService<IOptions<PlatformOptions>>().Value;
            var scope = provider.GetService<ITransactionScope>();
            GiftsDbContextOptions.Configure(optionsBuilder, connectionString, platformOptions.CommandTimeoutSeconds, scope?.Connection);
        });

        services.AddOptions<GiftOptions>()
            .Bind(configuration.GetSection(GiftOptions.SectionName))
            .ValidateDataAnnotations();

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<GiftService>();
        services.AddScoped<Contracts.IGiftsActivity, GiftActivityService>();
        services.AddHostedService<GiftExpiryJob>();
        return services;
    }
}
