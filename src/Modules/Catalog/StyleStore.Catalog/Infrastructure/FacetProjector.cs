using Microsoft.EntityFrameworkCore;
using StyleStore.Persistence;

namespace StyleStore.Catalog.Infrastructure;

/// <summary>
/// Rebuilds <c>catalog.variant_facets</c> for one product: size, colour, fit and material per active
/// variant, with in_stock = on_hand - reserved &gt; 0. Delete-and-insert in one transaction, so running it
/// twice gives the same rows and readers never see a half-built product.
/// </summary>
public sealed class FacetProjector(CommerceDbContext db)
{
    public async Task RebuildAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM catalog.variant_facets WHERE product_id = {productId}", cancellationToken);

        // inventory.stock is read in SQL on purpose: Catalog has no code reference to Inventory.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO catalog.variant_facets (variant_id, product_id, key, value, in_stock)
            SELECT v.id, v.product_id, f.key, f.value, coalesce(s.on_hand - s.reserved, 0) > 0
              FROM catalog.variants v
              JOIN catalog.colours c ON c.id = v.colour_id
              JOIN catalog.products p ON p.id = v.product_id
              LEFT JOIN inventory.stock s ON s.variant_id = v.id
             CROSS JOIN LATERAL (VALUES
                   ('size', v.size),
                   ('colour', lower(c.name)),
                   ('fit', lower(p.attributes ->> 'fit')),
                   ('material', lower(p.attributes ->> 'material'))) AS f(key, value)
             WHERE v.product_id = {productId}
               AND v.is_active
               AND f.value IS NOT NULL AND f.value <> ''
            """, cancellationToken);

        await tx.CommitAsync(cancellationToken);
    }
}
