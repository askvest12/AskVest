using AskVest.Modules.Notifications.Persistence;
using AskVest.Modules.Notifications.Services;
using AskVest.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Notifications;

public static class NotificationsModuleExtensions
{
    public static IServiceCollection AddNotificationsModule(
        this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Notifications")
            ?? configuration.GetConnectionString("Platform")
            ?? throw new InvalidOperationException("ConnectionStrings:Notifications or ConnectionStrings:Platform is required.");

        services.AddDbContext<NotificationsDbContext>((IServiceProvider provider, DbContextOptionsBuilder optionsBuilder) =>
        {
            var platformOptions = provider.GetRequiredService<IOptions<PlatformOptions>>().Value;
            var scope = provider.GetService<ITransactionScope>();
            NotificationsDbContextOptions.Configure(optionsBuilder, connectionString, platformOptions.CommandTimeoutSeconds, scope?.Connection);
        });

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<Contracts.INotifications, NotificationWriter>();
        services.AddScoped<NotificationFeedService>();
        services.AddScoped<NotificationPreferenceService>();
        services.AddScoped<SupportTicketService>();
        return services;
    }
}
