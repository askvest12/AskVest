using AskVest.Modules.Insights.Configuration;
using AskVest.Modules.Insights.Persistence;
using AskVest.Modules.Insights.Services;
using AskVest.Modules.Insights.Source;
using AskVest.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Insights;

public static class InsightsModuleExtensions
{
    public static IServiceCollection AddInsightsModule(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddOptions<InsightsOptions>()
            .Bind(configuration.GetSection(InsightsOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        var connectionString = configuration.GetConnectionString("Insights")
            ?? configuration.GetConnectionString("Platform")
            ?? throw new InvalidOperationException("ConnectionStrings:Insights or ConnectionStrings:Platform is required.");

        services.AddDbContext<InsightsDbContext>((IServiceProvider provider, DbContextOptionsBuilder optionsBuilder) =>
        {
            var platformOptions = provider.GetRequiredService<IOptions<PlatformOptions>>().Value;
            var scope = provider.GetService<ITransactionScope>();
            InsightsDbContextOptions.Configure(optionsBuilder, connectionString, platformOptions.CommandTimeoutSeconds, scope?.Connection);
        });

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<InsightIngestionService>();
        services.AddScoped<InsightFeedService>();
        services.AddScoped<Contracts.IInsightsOperator, InsightsOperatorService>();
        services.AddHostedService<Jobs.InsightIngestionJob>();

        switch (configuration.GetValue<string>("Insights:SourceProvider") ?? "fake")
        {
            case "fake" when !environment.IsProduction():
                services.AddSingleton<IInsightSource, FakeInsightSource>();
                break;
            case "fake":
                throw new InvalidOperationException("The fake insights source is refused in Production.");
            default:
                throw new InvalidOperationException(
                    "Insights:SourceProvider has no configured provider implementation.");
        }

        return services;
    }
}
