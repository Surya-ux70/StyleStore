using Dapper;
using Npgsql;

namespace StyleStore.Catalog.Queries;

/// <summary>One saved product. <see cref="Product"/> is null when it is no longer sold (archived or back to draft).</summary>
public sealed record WishlistEntry(Guid ProductId, DateTimeOffset AddedAt, ProductCard? Product);

/// <summary>Response of GET /account/wishlist: newest first.</summary>
public sealed record WishlistResult(IReadOnlyList<WishlistEntry> Items);

/// <summary>
/// The wishlist page and the hearts' state. The rows belong to the Identity module (identity.wishlist_items, which also
/// handles adding and removing); this reads them and adds the product cards, which the Catalog module owns.
/// </summary>
public sealed class WishlistCards(NpgsqlDataSource dataSource, ProductListing listing)
{
    public async Task<WishlistResult> GetAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        List<(Guid ProductId, DateTime AddedAt)> rows;
        await using (var conn = await dataSource.OpenConnectionAsync(cancellationToken))
        {
            rows = (await conn.QueryAsync<(Guid ProductId, DateTime AddedAt)>(new CommandDefinition(
                "SELECT product_id, created_at FROM identity.wishlist_items WHERE customer_id = @customerId ORDER BY created_at DESC, product_id",
                new { customerId }, cancellationToken: cancellationToken))).ToList();
        }

        var cards = (await listing.CardsAsync([.. rows.Select(r => r.ProductId)], cancellationToken)).ToDictionary(c => c.Id);
        return new WishlistResult([.. rows.Select(r => new WishlistEntry(
            r.ProductId, new DateTimeOffset(DateTime.SpecifyKind(r.AddedAt, DateTimeKind.Utc)), cards.GetValueOrDefault(r.ProductId)))]);
    }
}
