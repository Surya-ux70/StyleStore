using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StyleStore.Persistence;
using StyleStore.Platform.Domain;
using StyleStore.SharedKernel;

namespace StyleStore.Platform.Outbox;

/// <summary>
/// Delivers pending outbox events to their <see cref="IOutboxHandler"/>s. Rows are claimed with
/// FOR UPDATE SKIP LOCKED so several workers never handle the same event. A failing event is retried on
/// later passes until it has been tried <see cref="MaxAttempts"/> times; after that it stays unprocessed
/// with its error for a human to look at. An event type with no handler is marked processed with a note.
/// </summary>
public sealed class OutboxDispatcher(IServiceScopeFactory scopes, IClock clock, ILogger<OutboxDispatcher> logger)
{
    public const int MaxAttempts = 5;
    public const int BatchSize = 50;
    private const int MaxErrorLength = 500;

    /// <summary>Handles one batch and returns how many events it looked at (0 means the outbox is idle).</summary>
    public async Task<int> DispatchBatchAsync(CancellationToken cancellationToken)
    {
        await using var claimScope = scopes.CreateAsyncScope();
        var db = claimScope.ServiceProvider.GetRequiredService<CommerceDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        var batch = await db.Set<OutboxMessage>()
            .FromSqlInterpolated(
                $"""
                SELECT * FROM platform.outbox_messages
                 WHERE processed_at IS NULL AND attempts < {MaxAttempts}
                 ORDER BY occurred_at
                 LIMIT {BatchSize}
                 FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);

        foreach (var message in batch)
        {
            await DeliverAsync(message, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return batch.Count;
    }

    /// <summary>Runs batches until the outbox is empty (used by tests and one-off runs).</summary>
    public async Task<int> DrainAsync(CancellationToken cancellationToken)
    {
        var total = 0;
        int n;
        while ((n = await DispatchBatchAsync(cancellationToken)) > 0)
        {
            total += n;
            if (total > 100_000)
            {
                break;
            }
        }

        return total;
    }

    private async Task DeliverAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        // A fresh scope per event: its own DbContext, so a failed handler cannot poison the next one.
        await using var scope = scopes.CreateAsyncScope();
        var handlers = scope.ServiceProvider.GetServices<IOutboxHandler>()
            .Where(h => h.EventType == message.Type).ToList();

        message.Attempts++;
        try
        {
            foreach (var handler in handlers)
            {
                await handler.HandleAsync(message.Id, message.PayloadJson, cancellationToken);
            }

            message.ProcessedAt = clock.UtcNow;
            if (handlers.Any(h => h.ErasePayloadWhenDone))
            {
                message.PayloadJson = "{}";
            }

            message.Error = handlers.Count == 0 ? $"No handler for event type '{message.Type}'." : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            message.Error = ex.Message.Length > MaxErrorLength ? ex.Message[..MaxErrorLength] : ex.Message;
            logger.LogWarning(ex, "Outbox event {MessageId} ({Type}) failed on attempt {Attempt}", message.Id, message.Type, message.Attempts);
        }
    }
}
