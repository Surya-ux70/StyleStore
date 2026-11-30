namespace StyleStore.Cart.Domain;

/// <summary>
/// A bag (cart.carts). A guest's bag is found by its id, which the ss_cart cookie holds; a signed-in customer has at most
/// one bag, found by <see cref="CustomerId"/>. Prices are never stored here: they are read fresh every time.
/// </summary>
public sealed class ShoppingCart
{
    public Guid Id { get; set; }

    /// <summary>Null for a guest bag.</summary>
    public Guid? CustomerId { get; set; }

    public string? CouponCode { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Pushed forward on every change; CleanupExpiredCarts removes bags past this.</summary>
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>One variant in a bag, 1 to 10 units (cart.cart_lines).</summary>
public sealed class CartLine
{
    public Guid Id { get; set; }

    public Guid CartId { get; set; }

    public Guid VariantId { get; set; }

    public int Quantity { get; set; }

    /// <summary>Keeps lines in the order they were added. Not in the LLD's reference block; added in M5 for that order.</summary>
    public DateTimeOffset AddedAt { get; set; }
}
