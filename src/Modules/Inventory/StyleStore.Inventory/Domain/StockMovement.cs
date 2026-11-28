namespace StyleStore.Inventory.Domain;

/// <summary>Append-only ledger of stock changes. Reason: reserve, sale, release, return_restock, adjustment.</summary>
public sealed class StockMovement
{
    public long Id { get; set; }

    public Guid VariantId { get; set; }

    public int Delta { get; set; }

    public required string Reason { get; set; }

    public Guid? RefId { get; set; }

    /// <summary>Set by the database default (now()).</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
