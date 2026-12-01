using AskVest.Modules.Insights.Configuration;
using AskVest.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AskVest.Modules.Insights.Jobs;

/// <summary>
/// Periodically pulls insights from the configured source. A session-level
/// advisory lock keeps exactly one instance ingesting.
/// </summary>
internal sealed class InsightIngestionJob(
    IServiceScopeFactory scopeFactory,
    NpgsqlDataSource dataSource,
    IOptions<InsightsOptions> options,
    TimeProvider timeProvider,
    ILogger<InsightIngestionJob> logger) : BackgroundService
{
    internal const long AdvisoryLockKey = 2026120114L;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunLockedCycleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Insights ingestion cycle failed unexpectedly.");
            }

            try
            {
                await Task.Delay(
                    TimeSpan.FromMinutes(Math.Max(1, options.Value.IngestionIntervalMinutes)),
                    timeProvider,
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task RunLockedCycleAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var acquire = new NpgsqlCommand(
            "SELECT pg_try_advisory_lock(@key)", connection);
        acquire.Parameters.AddWithValue("key", AdvisoryLockKey);
        if (await acquire.ExecuteScalarAsync(cancellationToken) is not true)
        {
            return;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var service = scope.ServiceProvider
                .GetRequiredService<Services.InsightIngestionService>();
            await service.IngestAsync(cancellationToken);
        }
        finally
        {
            await using var release = new NpgsqlCommand(
                "SELECT pg_advisory_unlock(@key)", connection);
            release.Parameters.AddWithValue("key", AdvisoryLockKey);
            await release.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
