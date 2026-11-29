namespace StyleStore.Inventory.Domain;

/// <summary>
/// inventory.stock_alerts: a customer asked to hear when a sold-out variant is back ("notify me"). One row per customer and
/// variant; <see cref="NotifiedAt"/> is set when the email is queued, and asking again re-arms the row.
/// </summary>
public sealed class StockAlert
{
    public Guid CustomerId { get; set; }

    public Guid VariantId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? NotifiedAt { get; set; }
}
