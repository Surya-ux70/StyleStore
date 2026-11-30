using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Persistence;

namespace StyleStore.Cart;

/// <summary><see cref="ICheckoutCart"/>: the customer's bag with live prices for checkout, and emptying what was bought.</summary>
public sealed class CheckoutCartReader(NpgsqlDataSource dataSource, CommerceDbContext db) : ICheckoutCart
{
    public async Task<CheckoutCart?> LoadAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var find = new NpgsqlCommand("SELECT id, coupon_code FROM cart.carts WHERE customer_id = @c", conn);
        find.Parameters.AddWithValue("c", customerId);
        Guid cartId;
        string? coupon;
        await using (var reader = await find.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            cartId = reader.GetGuid(0);
            coupon = reader.IsDBNull(1) ? null : reader.GetString(1);
        }

        var lines = await CartReader.LinesAsync(conn, cartId, cancellationToken);
        return new CheckoutCart(cartId, coupon, lines.Select(l => new CheckoutCartLine(
            l.VariantId, l.ProductId, l.Title, l.Colour, l.Size, l.Sku, l.HsnCode, l.Quantity, l.PriceMinor, l.CompareAtMinor, l.Problem)).ToList());
    }

    public async Task RemovePurchasedAsync(Guid cartId, IReadOnlyList<(Guid VariantId, int Quantity)> bought, CancellationToken cancellationToken = default)
    {
        foreach (var (variantId, quantity) in bought)
        {
            // Lines the shopper grew after starting checkout keep the extra units.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM cart.cart_lines WHERE cart_id = {cartId} AND variant_id = {variantId} AND quantity <= {quantity};
                UPDATE cart.cart_lines SET quantity = quantity - {quantity} WHERE cart_id = {cartId} AND variant_id = {variantId} AND quantity > {quantity};
                """, cancellationToken);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cart.carts SET coupon_code = NULL, updated_at = now() WHERE id = {cartId}", cancellationToken);
    }
}
