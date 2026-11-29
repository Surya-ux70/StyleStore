namespace StyleStore.Identity.Domain;

/// <summary>identity.wishlist_items: a product a customer saved with the heart. One row per customer and product.</summary>
public sealed class WishlistItem
{
    public Guid CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public Guid ProductId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
