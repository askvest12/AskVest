using AskVest.Modules.Ledger.Contracts;
using AskVest.Modules.Portfolio.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AskVest.Modules.Portfolio.Services;

/// <summary>
/// Periodically snapshots every active user's portfolio per book. A
/// session-level advisory lock keeps exactly one instance working; each
/// user capture runs in the shared scope so failures stay isolated.
/// </summary>
internal sealed class PortfolioSnapshotJob(
    IServiceScopeFactory scopeFactory,
    NpgsqlDataSource dataSource,
    IOptions<PortfolioOptions> options,
    TimeProvider timeProvider,
    ILogger<PortfolioSnapshotJob> logger) : BackgroundService
{
    internal const long AdvisoryLockKey = 2026113012L;

    private static readonly Book[] Books = [Book.Practice, Book.Real];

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
                logger.LogError(exception, "Portfolio snapshot cycle failed unexpectedly.");
            }

            try
            {
                await Task.Delay(
                    TimeSpan.FromMinutes(options.Value.SnapshotIntervalMinutes),
                    timeProvider,
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    internal async Task<bool> RunCycleAsync(CancellationToken cancellationToken)
        => await RunLockedCycleAsync(cancellationToken);

    private async Task<bool> RunLockedCycleAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using (var lockCommand = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection))
        {
            lockCommand.Parameters.AddWithValue("key", AdvisoryLockKey);
            var acquired = await lockCommand.ExecuteScalarAsync(cancellationToken);
            if (acquired is not true)
            {
                return false;
            }
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var ledger = scope.ServiceProvider.GetRequiredService<ILedger>();
            var snapshots = scope.ServiceProvider.GetRequiredService<PortfolioSnapshotService>();
            var now = timeProvider.GetUtcNow();
            foreach (var book in Books)
            {
                var users = await ledger.GetActiveUserIdsAsync(book, cancellationToken);
                if (users.IsFailure)
                {
                    continue;
                }

                foreach (var userId in users.Value)
                {
                    try
                    {
                        await snapshots.CaptureAsync(userId, book, now, cancellationToken);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        logger.LogError(
                            exception,
                            "Portfolio snapshot failed for user {UserId} book {Book}.",
                            userId, book);
                    }
                }
            }

            return true;
        }
        finally
        {
            await using var unlockCommand = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", connection);
            unlockCommand.Parameters.AddWithValue("key", AdvisoryLockKey);
            await unlockCommand.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
