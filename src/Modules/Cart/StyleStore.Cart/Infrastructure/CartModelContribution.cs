using Microsoft.EntityFrameworkCore;
using StyleStore.Cart.Domain;
using StyleStore.Persistence;

namespace StyleStore.Cart.Infrastructure;

/// <summary>EF Core mapping for the "cart" schema: cart.carts and cart.cart_lines as written in the LLD (plus added_at).</summary>
public sealed class CartModelContribution : IModelContribution
{
    public const string Schema = "cart";

    /// <summary>Full name of the Catalog entity that lines point at (no code reference to Catalog).</summary>
    public const string CatalogVariantEntity = "StyleStore.Catalog.Domain.Variant";

    /// <summary>Full name of the Identity entity that customer bags point at.</summary>
    public const string IdentityCustomerEntity = "StyleStore.Identity.Domain.Customer";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ShoppingCart>(e =>
        {
            e.ToTable("carts", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
            // One bag per customer; guests (null) are not limited.
            e.HasIndex(x => x.CustomerId).IsUnique().HasFilter("customer_id IS NOT NULL").HasDatabaseName("ux_carts_customer");
            e.HasIndex(x => x.ExpiresAt).HasDatabaseName("ix_carts_expires");
            e.HasOne(IdentityCustomerEntity, null).WithMany().HasForeignKey(nameof(ShoppingCart.CustomerId)).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CartLine>(e =>
        {
            e.ToTable("cart_lines", Schema, t => t.HasCheckConstraint("ck_cart_lines_quantity", "quantity BETWEEN 1 AND 10"));
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.CartId, x.VariantId }).IsUnique();
            e.HasIndex(x => x.VariantId);
            e.Property(x => x.AddedAt).HasDefaultValueSql("now()");
            e.HasOne<ShoppingCart>().WithMany().HasForeignKey(x => x.CartId).OnDelete(DeleteBehavior.Cascade);
            // A variant the admin deletes simply drops out of every bag.
            e.HasOne(CatalogVariantEntity, null).WithMany().HasForeignKey(nameof(CartLine.VariantId)).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
