using EventBooking.Application.Services;

namespace EventBooking.Api.Background;

/// <summary>
/// Every 30 seconds: release holds nobody paid for (and offer them to the waitlist).
/// Each run uses its own DI scope, because DbContext is per-request ("scoped").
/// </summary>
public sealed class HoldExpiryWorker(IServiceScopeFactory scopes, TimeProvider time, ILogger<HoldExpiryWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var orders = scope.ServiceProvider.GetRequiredService<OrderService>();
                var released = await orders.ExpireDueAsync(time.GetUtcNow().UtcDateTime, stoppingToken);
                if (released > 0)
                    logger.LogInformation("Released {Count} expired hold(s)", released);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Hold expiry run failed; will retry");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
