namespace StyleStore.Pricing.Domain;

/// <summary>Coupon kinds, stored as text in pricing.coupons.kind.</summary>
public static class CouponKinds
{
    /// <summary><c>value</c> percent off the bag (1–90), capped by <c>max_discount_minor</c> when set.</summary>
    public const string Percent = "percent";

    /// <summary><c>value</c> paise off the bag, never more than the bag.</summary>
    public const string Flat = "flat";

    /// <summary>No delivery fee. Not in the LLD's reference CHECK; added in M5 because the Build Plan lists it.</summary>
    public const string FreeShipping = "free_shipping";

    /// <summary>Buy X get Y: <c>rules</c> {"buy": X, "get": Y}; the cheapest Y of every X+Y units get <c>value</c> percent off (100 = free).</summary>
    public const string BuyXGetY = "bxgy";

    public static readonly string[] All = [Percent, Flat, FreeShipping, BuyXGetY];
}

/// <summary>A discount code (pricing.coupons). The code is the key and is kept in upper case.</summary>
public sealed class Coupon
{
    public required string Code { get; set; }

    public required string Kind { get; set; }

    public int Value { get; set; }

    /// <summary>The bag (before the coupon) must be at least this much.</summary>
    public long? MinCartMinor { get; set; }

    public long? MaxDiscountMinor { get; set; }

    public DateTimeOffset? StartsAt { get; set; }

    public DateTimeOffset? EndsAt { get; set; }

    /// <summary>Total orders that may use the code; null for no limit.</summary>
    public int? UsageLimit { get; set; }

    public int? PerCustomerLimit { get; set; }

    public int UsedCount { get; set; }

    /// <summary>Extra rules as JSON (buy X get Y quantities).</summary>
    public string? RulesJson { get; set; }

    /// <summary>False while the admin has paused the code. Not in the LLD's reference block; added in M5 for "pause".</summary>
    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// One order's use of a coupon (pricing.coupon_redemptions), for per-customer limits and the usage report. Not in the LLD's
/// reference block; added in M5 because those features need it.
/// </summary>
public sealed class CouponRedemption
{
    public long Id { get; set; }

    public required string Code { get; set; }

    public Guid CustomerId { get; set; }

    public Guid OrderId { get; set; }

    public long DiscountMinor { get; set; }

    public DateTimeOffset RedeemedAt { get; set; }
}
