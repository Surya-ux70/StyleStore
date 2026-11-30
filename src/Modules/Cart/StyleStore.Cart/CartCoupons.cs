using Dapper;
using Npgsql;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Cart;

/// <param name="Error">Why the code was refused (shown to the shopper), or null when it was saved on the bag.</param>
public sealed record CouponChange(Guid? CartId, string? Error);

/// <summary>
/// POST and DELETE /cart/coupon. A code that cannot be used at all (unknown, paused, expired, used up) is refused and not
/// saved. A valid code that gives nothing yet (minimum not met) is saved and the bag says what is missing.
/// </summary>
public sealed class CartCoupons(CartService carts, CartQueries queries, IPricingEngine pricing, NpgsqlDataSource dataSource, IClock clock)
{
    public async Task<CouponChange> ApplyAsync(CartOwner owner, string? typed, CancellationToken cancellationToken = default)
    {
        var code = pricing.NormaliseCode(typed);
        if (code is null)
        {
            return new CouponChange(null, "This code isn't valid");
        }

        var cartId = await carts.FindAsync(owner, cancellationToken);
        if (cartId is null)
        {
            return new CouponChange(null, "Add something to your bag first");
        }

        var (lines, header) = await queries.LoadAsync(cartId.Value, cancellationToken);
        var price = await queries.PriceAsync(lines.Where(l => l.Problem is null).ToList(), code, header?.CustomerId, cancellationToken);
        if (price.Coupon is { Valid: false } refused)
        {
            return new CouponChange(cartId, refused.Error);
        }

        await SetAsync(cartId.Value, code, cancellationToken);
        return new CouponChange(cartId, null);
    }

    public async Task<Guid?> RemoveAsync(CartOwner owner, CancellationToken cancellationToken = default)
    {
        var cartId = await carts.FindAsync(owner, cancellationToken);
        if (cartId is not null)
        {
            await SetAsync(cartId.Value, null, cancellationToken);
        }

        return cartId;
    }

    private async Task SetAsync(Guid cartId, string? code, CancellationToken cancellationToken)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE cart.carts SET coupon_code = @code, updated_at = @now WHERE id = @cartId",
            new { code, now = clock.UtcNow, cartId }, cancellationToken: cancellationToken));
    }
}
