using StyleStore.Platform.Jobs;

namespace StyleStore.Worker;

/// <summary>Polls platform.jobs every second (sooner when busy) and runs the janitor and queues recurring jobs every 30 seconds.</summary>
public sealed class JobRunnerService(JobRunner runner, ILogger<JobRunnerService> logger) : BackgroundService
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan JanitorEvery = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Job runner started for {Types}", string.Join(", ", runner.JobTypes));
        var nextJanitor = DateTimeOffset.UtcNow;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (DateTimeOffset.UtcNow >= nextJanitor)
                {
                    var recovered = await runner.RecoverAbandonedAsync(stoppingToken);
                    if (recovered > 0)
                    {
                        logger.LogWarning("Re-queued {Count} jobs left running by a stopped worker", recovered);
                    }

                    await runner.EnqueueRecurringAsync(stoppingToken);

                    nextJanitor = DateTimeOffset.UtcNow + JanitorEvery;
                }

                var started = await runner.StartDueAsync(stoppingToken);
                if (started.Count > 0)
                {
                    continue; // more may be waiting
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Job runner pass failed");
            }

            try
            {
                await Task.Delay(Poll, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
