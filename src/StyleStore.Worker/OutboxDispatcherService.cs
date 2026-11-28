using StyleStore.Platform.Outbox;

namespace StyleStore.Worker;

/// <summary>Polls the outbox: handles a batch, and sleeps a second only when there was nothing to do.</summary>
public sealed class OutboxDispatcherService(OutboxDispatcher dispatcher, ILogger<OutboxDispatcherService> logger) : BackgroundService
{
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ErrorDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = IdleDelay;
            try
            {
                var handled = await dispatcher.DispatchBatchAsync(stoppingToken);
                if (handled > 0)
                {
                    logger.LogInformation("Outbox: handled {Count} events", handled);
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Database down or similar: keep the worker alive and try again shortly.
                logger.LogError(ex, "Outbox dispatch pass failed");
                delay = ErrorDelay;
            }

            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
