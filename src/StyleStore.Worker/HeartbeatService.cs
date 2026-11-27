using StyleStore.SharedKernel;

namespace StyleStore.Worker;

/// <summary>
/// Stand-in for the job loop. In M1 this is replaced by a loop that claims rows from
/// <c>platform.jobs</c> with <c>FOR UPDATE SKIP LOCKED</c> and runs the matching handler.
/// </summary>
public sealed class HeartbeatService(IClock clock, ILogger<HeartbeatService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("Worker alive at {Time}", clock.UtcNow);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
