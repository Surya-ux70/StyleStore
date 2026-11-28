using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using StyleStore.Persistence;

namespace StyleStore.Catalog.Infrastructure;

/// <summary>
/// ProductChanged outbox event ({"productId": "..."}) → two jobs (LLD sections 15 and 16): RebuildFacets, debounced so a burst
/// of saves to one product rebuilds once, and RevalidatePages, so the storefront refreshes the product and the listings.
/// </summary>
public sealed class ProductChangedHandler(IJobQueue jobs, IConfiguration configuration) : IOutboxHandler
{
    public const string Type = SharedEvents.ProductChanged;

    public string EventType => Type;

    /// <summary>Jobs:FacetDebounceSeconds (default 30, as in the LLD).</summary>
    private TimeSpan Debounce => TimeSpan.FromSeconds(Math.Max(0, configuration.GetValue("Jobs:FacetDebounceSeconds", 30)));

    public async Task HandleAsync(Guid messageId, string payloadJson, CancellationToken cancellationToken)
    {
        using var doc = JsonDocument.Parse(payloadJson);
        if (!doc.RootElement.TryGetProperty("productId", out var id) || !id.TryGetGuid(out var productId))
        {
            throw new InvalidOperationException($"ProductChanged event {messageId} has no valid productId.");
        }

        await jobs.EnqueueAsync(RebuildFacetsHandler.Type, new { productId },
            new JobOptions(DedupeKey: $"facets:{productId}", Delay: Debounce), cancellationToken);
        await jobs.EnqueueAsync(SharedJobs.RevalidatePages, SharedJobs.RevalidatePayload($"product:{productId}", "catalog"),
            new JobOptions(DedupeKey: $"reval:product:{productId}", Delay: Debounce, MaxAttempts: 5), cancellationToken);

        // The product may now match (or no longer match) automatic collections. One refresh covers a burst of product saves.
        await jobs.EnqueueAsync(RefreshCollectionsHandler.Type, new { }, new JobOptions(DedupeKey: "collections:refresh", Delay: Debounce), cancellationToken);
    }
}

/// <summary>Rebuilds a product's facets, then tells the API (PostgreSQL NOTIFY) to drop its cached catalog responses.</summary>
public sealed class RebuildFacetsHandler(FacetProjector projector, CommerceDbContext db) : IJobHandler
{
    public const string Type = "RebuildFacets";

    public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        using var doc = JsonDocument.Parse(job.PayloadJson);
        var productId = doc.RootElement.GetProperty("productId").GetGuid();

        await projector.RebuildAsync(productId, cancellationToken);

        // After the rebuild has committed, so the API never re-caches the old facets.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_notify({CatalogChanges.Channel}, {productId.ToString()})", cancellationToken);
    }
}
