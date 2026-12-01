using AskVest.Modules.Trading.Configuration;
using AskVest.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AskVest.Modules.Trading.Services;

/// <summary>
/// Periodically reconciles issuer gateway positions and settlement cash
/// against local records. A session-level advisory lock keeps exactly one
/// instance working.
/// </summary>
internal sealed class TradingReconciliationJob(
    IServiceScopeFactory scopeFactory,
    NpgsqlDataSource dataSource,
    IOptions<TradingOptions> options,
    TimeProvider timeProvider,
    ILogger<TradingReconciliationJob> logger) : BackgroundService
{
    internal const long AdvisoryLockKey = 2026120113L;

    private DateTimeOffset _lastRetentionAt = DateTimeOffset.MinValue;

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
                logger.LogError(exception, "Trading reconciliation cycle failed unexpectedly.");
            }

            try
            {
                await Task.Delay(
                    TimeSpan.FromMinutes(options.Value.ReconciliationIntervalMinutes),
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
            var service = scope.ServiceProvider.GetRequiredService<TradingReconciliationService>();
            await service.RunAsync(cancellationToken);
            var now = timeProvider.GetUtcNow();
            if (now - _lastRetentionAt >= TimeSpan.FromHours(20))
            {
                var deleted = await service.RunRetentionAsync(cancellationToken);
                _lastRetentionAt = now;
                if (deleted > 0 && logger.IsEnabled(LogLevel.Information))
                {
                    logger.LogInformation(
                        "Trading reconciliation retention deleted {Count} old findings.", deleted);
                }
            }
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
