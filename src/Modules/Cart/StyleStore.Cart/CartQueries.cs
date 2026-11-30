using Dapper;
using Npgsql;
using StyleStore.Persistence;

namespace StyleStore.Cart;

/// <summary>
/// Builds the bag a shopper sees: live lines, then the shared pricing rules (coupon and delivery fee) over the lines that
/// can be bought, and whether checkout may start.
/// </summary>
public sealed class CartQueries(CartService carts, CartReader reader, IPricingEngine pricing, NpgsqlDataSource dataSource)
{
    public async Task<CartResponse> GetAsync(CartOwner owner, CancellationToken cancellationToken = default)
    {
        var cartId = await carts.FindAsync(owner, cancellationToken);
        return cartId is null ? CartResponse.Empty : await GetAsync(cartId.Value, cancellationToken);
    }

    public async Task<CartResponse> GetAsync(Guid cartId, CancellationToken cancellationToken = default)
    {
        var (lines, header) = await LoadAsync(cartId, cancellationToken);
        var views = await reader.ViewsAsync(cartId, lines, cancellationToken);
        var counted = lines.Where(l => l.Problem is null).ToList();
        var price = await PriceAsync(counted, header?.CouponCode, header?.CustomerId, cancellationToken);

        var mrp = counted.Sum(l => (l.CompareAtMinor ?? l.PriceMinor) * l.Quantity);
        var saleDiscount = mrp - price.SubtotalMinor;
        var totals = new CartTotals(
            mrp, saleDiscount, price.DiscountMinor, price.SubtotalMinor, price.ShippingMinor, price.TotalMinor, saleDiscount + price.DiscountMinor);
        var coupon = price.Coupon is { } c ? new CartCoupon(c.Code, c.Description, c.DiscountMinor, c.FreeShipping, c.Error) : null;
        var freeShipping = price.FreeShippingThresholdMinor is { } threshold ? new FreeShippingProgress(threshold, price.FreeShippingRemainingMinor) : null;

        return new CartResponse(
            views, lines.Sum(l => l.Quantity), coupon, totals, freeShipping, counted.Count > 0 && counted.Count == lines.Count);
    }

    /// <summary>Prices the bag's sellable lines (also used to check a coupon before it is saved).</summary>
    public Task<PriceResult> PriceAsync(IReadOnlyList<PricedLine> counted, string? couponCode, Guid? customerId, CancellationToken cancellationToken = default) =>
        pricing.PriceAsync(
            new PriceRequest(counted.Select(l => new PriceLine(l.VariantId, l.Quantity, l.PriceMinor)).ToList(), couponCode, customerId),
            cancellationToken);

    public async Task<(List<PricedLine> Lines, CartHeader? Header)> LoadAsync(Guid cartId, CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var header = await conn.QuerySingleOrDefaultAsync<CartHeader>(new CommandDefinition(
            "SELECT customer_id AS CustomerId, coupon_code AS CouponCode FROM cart.carts WHERE id = @cartId", new { cartId }, cancellationToken: cancellationToken));
        return (await CartReader.LinesAsync(conn, cartId, cancellationToken), header);
    }
}

/// <summary>The bag row's owner and coupon.</summary>
public sealed class CartHeader
{
    public Guid? CustomerId { get; set; }

    public string? CouponCode { get; set; }
}
