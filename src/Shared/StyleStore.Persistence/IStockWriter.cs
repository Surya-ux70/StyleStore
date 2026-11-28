namespace StyleStore.Persistence;

/// <param name="Ok">False when the change would take on-hand below what is reserved for checkouts.</param>
public sealed record StockChange(bool Ok, int Before, int After, int Reserved);

/// <summary>
/// Changes stock (owned by the Inventory module) from other modules, inside the caller's transaction. Every change records a
/// movement with its reason, so the history explains every number.
/// </summary>
public interface IStockWriter
{
    /// <summary>Sets on-hand to an exact count (creating the stock row if the variant has none).</summary>
    Task<StockChange> SetOnHandAsync(Guid variantId, int onHand, string reason, Guid? refId = null, CancellationToken cancellationToken = default);

    /// <summary>Adds (or, when negative, removes) units.</summary>
    Task<StockChange> AdjustAsync(Guid variantId, int delta, string reason, Guid? refId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// For variants that are about to be deleted: removes their stock rows and history. Refused (false, nothing changed) when
    /// any of them has units on hand or reserved, because then they are real stock, not a mistake being tidied up.
    /// </summary>
    Task<bool> TryRemoveAsync(IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken = default);
}
