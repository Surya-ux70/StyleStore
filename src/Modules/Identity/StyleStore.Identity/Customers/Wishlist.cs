using Dapper;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Identity.Customers;

public enum WishlistOutcome
{
    Added,
    AlreadyThere,
    UnknownProduct,
    Full,
}

/// <summary>
/// Saving and removing wishlist products (POST and DELETE /account/wishlist). Reading the list with product cards lives in
/// the Catalog module, which owns the card data. Only active products can be added; adding twice is harmless.
/// </summary>
public sealed class Wishlist(CommerceDbContext db, NpgsqlDataSource dataSource, IClock clock)
{
    public const int MaxItems = 200;

    public async Task<(WishlistOutcome Outcome, DateTimeOffset? AddedAt)> AddAsync(Guid customerId, Guid productId, CancellationToken cancellationToken = default)
    {
        var existing = await db.Set<WishlistItem>().AsNoTracking()
            .Where(w => w.CustomerId == customerId && w.ProductId == productId).Select(w => (DateTimeOffset?)w.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            return (WishlistOutcome.AlreadyThere, existing);
        }

        await using (var conn = await dataSource.OpenConnectionAsync(cancellationToken))
        {
            var active = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM catalog.products WHERE id = @productId AND status = 'active')", new { productId }, cancellationToken: cancellationToken));
            if (!active)
            {
                return (WishlistOutcome.UnknownProduct, null);
            }
        }

        if (await db.Set<WishlistItem>().CountAsync(w => w.CustomerId == customerId, cancellationToken) >= MaxItems)
        {
            return (WishlistOutcome.Full, null);
        }

        var now = Microseconds(clock.UtcNow);
        // A double tap may race the check above; the primary key keeps one row and the second insert does nothing.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO identity.wishlist_items (customer_id, product_id, created_at) VALUES ({customerId}, {productId}, {now}) ON CONFLICT DO NOTHING",
            cancellationToken);
        return (WishlistOutcome.Added, now);
    }

    public Task<int> RemoveAsync(Guid customerId, Guid productId, CancellationToken cancellationToken = default) =>
        db.Set<WishlistItem>().Where(w => w.CustomerId == customerId && w.ProductId == productId).ExecuteDeleteAsync(cancellationToken);

    /// <summary>PostgreSQL keeps microseconds; trimming here makes the answer equal what is read back later.</summary>
    private static DateTimeOffset Microseconds(DateTimeOffset value) => value.AddTicks(-(value.Ticks % 10));
}
