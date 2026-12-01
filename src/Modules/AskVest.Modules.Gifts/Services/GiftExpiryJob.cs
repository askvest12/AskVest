using AskVest.Modules.Gifts.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Gifts.Services;

/// <summary>
/// Releases expired pending gifts back to their senders. Each gift expires
/// in its own transaction so one failure never blocks the batch.
/// </summary>
public sealed class GiftExpiryJob(
    IServiceScopeFactory scopeFactory,
    IOptions<GiftOptions> options,
    TimeProvider timeProvider,
    ILogger<GiftExpiryJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(30, options.Value.ExpiryJobIntervalSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, timeProvider, stoppingToken);
                await using var scope = scopeFactory.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<GiftService>();
                var expired = await service.ExpireDueAsync(stoppingToken);
                if (expired > 0 && logger.IsEnabled(LogLevel.Information))
                {
                    logger.LogInformation("Expired {Count} pending gifts.", expired);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Gift expiry cycle failed.");
            }
        }
    }
}
