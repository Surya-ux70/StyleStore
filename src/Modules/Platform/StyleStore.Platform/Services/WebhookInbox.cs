using Microsoft.EntityFrameworkCore;
using StyleStore.Persistence;
using StyleStore.Platform.Domain;
using StyleStore.SharedKernel;

namespace StyleStore.Platform.Services;

/// <summary><see cref="IWebhookInbox"/> over platform.webhook_events: the primary key (provider, event id) makes repeats harmless.</summary>
public sealed class WebhookInbox(CommerceDbContext db, IClock clock) : IWebhookInbox
{
    public async Task<bool> TryRecordAsync(string provider, string eventId, string payloadJson, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO platform.webhook_events (provider, event_id, payload, received_at) VALUES ({provider}, {eventId}, {payloadJson}::jsonb, {now})
            ON CONFLICT (provider, event_id) DO NOTHING
            """, cancellationToken);
        return inserted == 1;
    }

    public Task MarkProcessedAsync(string provider, string eventId, CancellationToken cancellationToken = default) =>
        db.Set<WebhookEvent>().Where(e => e.Provider == provider && e.EventId == eventId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ProcessedAt, clock.UtcNow), cancellationToken);
}
