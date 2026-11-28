using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StyleStore.Persistence;

namespace StyleStore.Catalog.Infrastructure;

/// <summary>
/// Turns a ProductChanged outbox event ({"productId": "..."}) into a facet rebuild, then tells the API
/// (PostgreSQL NOTIFY) to drop its cached catalog responses.
/// </summary>
public sealed class ProductChangedHandler(FacetProjector projector, CommerceDbContext db) : IOutboxHandler
{
    public const string Type = "ProductChanged";

    public string EventType => Type;

    public async Task HandleAsync(Guid messageId, string payloadJson, CancellationToken cancellationToken)
    {
        using var doc = JsonDocument.Parse(payloadJson);
        if (!doc.RootElement.TryGetProperty("productId", out var id) || !id.TryGetGuid(out var productId))
        {
            throw new InvalidOperationException($"ProductChanged event {messageId} has no valid productId.");
        }

        await projector.RebuildAsync(productId, cancellationToken);

        // After the rebuild has committed, so the API never re-caches the old facets.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_notify({CatalogChanges.Channel}, {productId.ToString()})", cancellationToken);
    }
}
