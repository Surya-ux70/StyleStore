namespace StyleStore.Persistence;

/// <summary>A line to price: today's unit price from the catalog, never a price from the browser.</summary>
public sealed record PriceLine(Guid VariantId, int Quantity, long UnitPriceMinor);

/// <param name="CustomerId">Null for a guest; per-customer coupon limits are then checked at checkout, after sign-in.</param>
public sealed record PriceRequest(IReadOnlyList<PriceLine> Lines, string? CouponCode, Guid? CustomerId);

/// <summary>
/// The coupon's effect. <see cref="Valid"/> false means the code cannot be used at all (unknown, paused, expired, used up)
/// and should be taken off the bag; a valid code can still give nothing yet (<see cref="Error"/> set, for example
/// "Add ₹300 more to use SAVE10").
/// </summary>
public sealed record CouponOutcome(string Code, bool Valid, string Description, long DiscountMinor, bool FreeShipping, string? Error);

/// <summary>A line's share of the coupon discount, so tax and invoices can be worked out per line.</summary>
public sealed record LineDiscount(Guid VariantId, long DiscountMinor);

/// <param name="FreeShippingThresholdMinor">Null when delivery is always free.</param>
/// <param name="FreeShippingRemainingMinor">How much more (after discounts) would make delivery free; 0 when it already is.</param>
public sealed record PriceResult(
    long SubtotalMinor, long DiscountMinor, IReadOnlyList<LineDiscount> LineDiscounts, long ShippingMinor, long TotalMinor,
    long? FreeShippingThresholdMinor, long FreeShippingRemainingMinor, CouponOutcome? Coupon);

/// <summary>
/// Prices a bag the same way everywhere (bag, checkout session): coupon rules and the delivery fee rule. Coupon use is
/// counted only when an order is placed (<see cref="RedeemAsync"/>).
/// </summary>
public interface IPricingEngine
{
    Task<PriceResult> PriceAsync(PriceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Normalises a typed code (trimmed, upper case) or returns null when it cannot be a code.</summary>
    string? NormaliseCode(string? code);

    /// <summary>Counts one use of the coupon for an order, in the caller's transaction. Safe to call twice for one order.</summary>
    Task RedeemAsync(string code, Guid customerId, Guid orderId, long discountMinor, CancellationToken cancellationToken = default);
}
