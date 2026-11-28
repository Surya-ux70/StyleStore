namespace StyleStore.Inventory.Domain;

/// <summary>Stock for one catalog variant (inventory.stock). The variant id is also the primary key.</summary>
public sealed class StockItem
{
    public Guid VariantId { get; set; }

    /// <summary>Physical units on the shelf. Never negative.</summary>
    public int OnHand { get; set; }

    /// <summary>Units held by active checkout reservations. Between 0 and <see cref="OnHand"/>.</summary>
    public int Reserved { get; set; }

    /// <summary>At or below this many available units the storefront shows "low stock". 0 is a valid value.</summary>
    public int LowStockThreshold { get; set; } = 3;

    /// <summary>Bumped by stock updates so concurrent writers can be detected.</summary>
    public int Version { get; set; }
}
