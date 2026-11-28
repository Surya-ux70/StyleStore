using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using StyleStore.Catalog.Admin;
using StyleStore.Persistence;

namespace StyleStore.Catalog.Infrastructure;

/// <summary>
/// CatalogStructureChanged outbox event (categories or collections changed) → refresh the automatic collections, drop the
/// API's cached catalog responses and revalidate the storefront's catalog pages (navigation and listings).
/// </summary>
public sealed class CatalogStructureChangedHandler(IJobQueue jobs) : IOutboxHandler
{
    public const string Type = "CatalogStructureChanged";

    public string EventType => Type;

    public async Task HandleAsync(Guid messageId, string payloadJson, CancellationToken cancellationToken)
    {
        await jobs.EnqueueAsync(RefreshCollectionsHandler.Type, new { notify = true }, new JobOptions(DedupeKey: "collections:structure"), cancellationToken);
        await jobs.EnqueueAsync(SharedJobs.RevalidatePages, SharedJobs.RevalidatePayload("catalog"),
            new JobOptions(DedupeKey: "reval:catalog", MaxAttempts: 5), cancellationToken);
    }
}

/// <summary>
/// RefreshCollections: re-applies every automatic collection's rules (after product changes, structure changes and every hour,
/// as "new in the last N days" moves with time). When a collection changed, or the job was asked to, the API drops its cached
/// catalog responses (PostgreSQL NOTIFY) and the storefront revalidates its catalog pages.
/// </summary>
public sealed class RefreshCollectionsHandler(CollectionMaterialiser materialiser, CommerceDbContext db, IJobQueue jobs, IConfiguration configuration) : IJobHandler
{
    public const string Type = "RefreshCollections";

    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        using var payload = JsonDocument.Parse(job.PayloadJson);
        var notify = payload.RootElement.TryGetProperty("notify", out var n) && n.ValueKind == JsonValueKind.True;

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var changed = await materialiser.RefreshAllAsync(cancellationToken);
        if (changed > 0)
        {
            var debounce = TimeSpan.FromSeconds(Math.Max(0, configuration.GetValue("Jobs:FacetDebounceSeconds", 30)));
            await jobs.EnqueueAsync(SharedJobs.RevalidatePages, SharedJobs.RevalidatePayload("catalog"),
                new JobOptions(DedupeKey: "reval:catalog", Delay: debounce, MaxAttempts: 5), cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        if (changed > 0 || notify)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_notify({CatalogChanges.Channel}, 'structure')", cancellationToken);
        }
    }
}
