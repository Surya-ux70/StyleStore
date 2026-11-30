using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using StyleStore.Persistence;
using StyleStore.Pricing.Domain;
using StyleStore.SharedKernel;

namespace StyleStore.Pricing;

/// <summary><see cref="IPricingEngine"/>: loads the coupon and the delivery rule, checks the code may be used, then calculates.</summary>
public sealed partial class PricingEngine(CommerceDbContext db, IStoreSettings settings, IClock clock) : IPricingEngine
{
    public async Task<PriceResult> PriceAsync(PriceRequest request, CancellationToken cancellationToken = default)
    {
        var shipping = await settings.GetAsync(ShippingSettings.Key, ShippingSettings.Default, cancellationToken);
        var code = NormaliseCode(request.CouponCode);
        if (code is null)
        {
            return PriceCalculator.Calculate(request.Lines, null, shipping);
        }

        var coupon = await db.Set<Coupon>().AsNoTracking().FirstOrDefaultAsync(c => c.Code == code, cancellationToken);
        if (coupon is null)
        {
            return PriceCalculator.Calculate(request.Lines, new CouponTerms(code, CouponKinds.Flat, 0, null, null), shipping, "This code isn't valid");
        }

        var problem = await ProblemAsync(coupon, request.CustomerId, cancellationToken);
        return PriceCalculator.Calculate(request.Lines, CouponTerms.From(coupon), shipping, problem);
    }

    public string? NormaliseCode(string? code)
    {
        var trimmed = code?.Trim().ToUpperInvariant();
        return trimmed is not null && CodePattern().IsMatch(trimmed) ? trimmed : null;
    }

    public async Task RedeemAsync(string code, Guid customerId, Guid orderId, long discountMinor, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        // The insert is what makes this safe to repeat: used_count only moves when a new redemption row is written.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            WITH ins AS (
              INSERT INTO pricing.coupon_redemptions (code, customer_id, order_id, discount_minor, redeemed_at)
              VALUES ({code}, {customerId}, {orderId}, {discountMinor}, {now})
              ON CONFLICT (code, order_id) DO NOTHING
              RETURNING code)
            UPDATE pricing.coupons SET used_count = used_count + 1 WHERE code IN (SELECT code FROM ins)
            """, cancellationToken);
    }

    /// <summary>Why the code cannot be used at all right now, or null when it can.</summary>
    private async Task<string?> ProblemAsync(Coupon coupon, Guid? customerId, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        if (!coupon.IsActive)
        {
            return "This code isn't valid";
        }

        if (coupon.StartsAt is { } starts && now < starts)
        {
            return "This code isn't active yet";
        }

        if (coupon.EndsAt is { } ends && now >= ends)
        {
            return "This code has expired";
        }

        if (coupon.UsageLimit is { } limit && coupon.UsedCount >= limit)
        {
            return "This code has been fully used";
        }

        if (coupon.PerCustomerLimit is { } perCustomer && customerId is { } customer)
        {
            var used = await db.Set<CouponRedemption>().CountAsync(r => r.Code == coupon.Code && r.CustomerId == customer, cancellationToken);
            if (used >= perCustomer)
            {
                return "You've already used this code";
            }
        }

        return null;
    }

    [GeneratedRegex("^[A-Z0-9][A-Z0-9-]{2,29}$")]
    private static partial Regex CodePattern();
}
