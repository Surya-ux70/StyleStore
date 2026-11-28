using System.Text.Json;
using StyleStore.Persistence;

namespace StyleStore.Catalog.Infrastructure;

/// <summary>Turns a ProductChanged outbox event ({"productId": "..."}) into a facet rebuild.</summary>
public sealed class ProductChangedHandler(FacetProjector projector) : IOutboxHandler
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
    }
}
