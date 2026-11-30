namespace StyleStore.Cart;

/// <summary>Builds the bag a shopper sees: live lines, totals over the lines that can be bought, and whether checkout may start.</summary>
public sealed class CartQueries(CartService carts, CartReader reader)
{
    public async Task<CartResponse> GetAsync(CartOwner owner, CancellationToken cancellationToken = default)
    {
        var cartId = await carts.FindAsync(owner, cancellationToken);
        return cartId is null ? CartResponse.Empty : await GetAsync(cartId.Value, cancellationToken);
    }

    public async Task<CartResponse> GetAsync(Guid cartId, CancellationToken cancellationToken = default)
    {
        var lines = await reader.LinesAsync(cartId, cancellationToken);
        var views = await reader.ViewsAsync(cartId, lines, cancellationToken);

        var counted = lines.Where(l => l.Problem is null).ToList();
        var subtotal = counted.Sum(l => l.PriceMinor * l.Quantity);
        var mrp = counted.Sum(l => (l.CompareAtMinor ?? l.PriceMinor) * l.Quantity);
        var saleDiscount = mrp - subtotal;
        var totals = new CartTotals(mrp, saleDiscount, 0, subtotal, 0, subtotal, saleDiscount);

        return new CartResponse(
            views, lines.Sum(l => l.Quantity), null, totals, null, counted.Count > 0 && counted.Count == lines.Count);
    }
}
