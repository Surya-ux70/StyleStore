using System.Globalization;
using System.Text.Json;
using StyleStore.Persistence;
using StyleStore.Pricing.Domain;

namespace StyleStore.Pricing;

/// <summary>The coupon terms the calculator needs (whether the code may be used at all is decided before).</summary>
public sealed record CouponTerms(string Code, string Kind, int Value, long? MinCartMinor, long? MaxDiscountMinor, int Buy = 0, int Get = 0)
{
    public static CouponTerms From(Coupon coupon)
    {
        var (buy, get) = (0, 0);
        if (coupon.Kind == CouponKinds.BuyXGetY && coupon.RulesJson is { } json)
        {
            using var doc = JsonDocument.Parse(json);
            buy = doc.RootElement.TryGetProperty("buy", out var b) ? b.GetInt32() : 0;
            get = doc.RootElement.TryGetProperty("get", out var g) ? g.GetInt32() : 0;
        }

        return new CouponTerms(coupon.Code, coupon.Kind, coupon.Value, coupon.MinCartMinor, coupon.MaxDiscountMinor, buy, get);
    }

    /// <summary>What shoppers read, for example "10% off up to ₹500 on orders of ₹1,499 or more".</summary>
    public string Describe()
    {
        var what = Kind switch
        {
            CouponKinds.Percent => MaxDiscountMinor is { } cap ? $"{Value}% off up to {PriceCalculator.Rupees(cap)}" : $"{Value}% off",
            CouponKinds.Flat => $"{PriceCalculator.Rupees(Value)} off",
            CouponKinds.FreeShipping => "Free delivery",
            _ => Value >= 100 ? $"Buy {Buy} get {Get} free" : $"Buy {Buy} get {Get} at {Value}% off",
        };
        return MinCartMinor is { } min && min > 0 ? $"{what} on orders of {PriceCalculator.Rupees(min)} or more" : what;
    }
}

/// <summary>
/// Pure bag maths, in paise with no rounding surprises: coupon discount (split across lines), then the delivery fee on what
/// is left. Percentages round down so the shop never gives more than promised.
/// </summary>
public static class PriceCalculator
{
    public static PriceResult Calculate(IReadOnlyList<PriceLine> lines, CouponTerms? coupon, ShippingSettings shipping, string? couponProblem = null)
    {
        var subtotal = lines.Sum(l => l.UnitPriceMinor * l.Quantity);
        var discounts = new long[lines.Count];
        var freeShipping = false;
        CouponOutcome? outcome = null;

        if (coupon is not null)
        {
            string? error = couponProblem;
            if (error is null && coupon.MinCartMinor is { } min && subtotal < min)
            {
                error = $"Add {Rupees(min - subtotal)} more to use {coupon.Code}";
            }

            if (error is null && lines.Count > 0)
            {
                switch (coupon.Kind)
                {
                    case CouponKinds.Percent:
                        var percentOff = subtotal * coupon.Value / 100;
                        Spread(lines, discounts, Math.Min(percentOff, coupon.MaxDiscountMinor ?? long.MaxValue));
                        break;
                    case CouponKinds.Flat:
                        Spread(lines, discounts, Math.Min(coupon.Value, subtotal));
                        break;
                    case CouponKinds.FreeShipping:
                        freeShipping = true;
                        break;
                    case CouponKinds.BuyXGetY:
                        BuyXGetY(lines, discounts, coupon);
                        if (discounts.Sum() == 0)
                        {
                            error = $"Add {coupon.Buy + coupon.Get} items to use {coupon.Code}";
                        }

                        break;
                }
            }

            outcome = new CouponOutcome(coupon.Code, couponProblem is null, coupon.Describe(), discounts.Sum(), freeShipping && error is null, error);
        }

        var discount = discounts.Sum();
        var afterDiscount = subtotal - discount;
        var alwaysFree = shipping.FreeAboveMinor <= 0;
        var fee = lines.Count == 0 || freeShipping || alwaysFree || afterDiscount >= shipping.FreeAboveMinor ? 0 : shipping.FeeMinor;
        var remaining = alwaysFree || freeShipping ? 0 : Math.Max(0, shipping.FreeAboveMinor - afterDiscount);

        return new PriceResult(
            subtotal, discount, lines.Select((l, i) => new LineDiscount(l.VariantId, discounts[i])).ToList(), fee, afterDiscount + fee,
            alwaysFree ? null : shipping.FreeAboveMinor, remaining, outcome);
    }

    /// <summary>"₹1,499" or "₹1,499.50": Indian digit grouping, paise only when there are some.</summary>
    public static string Rupees(long minor)
    {
        // Grouped by hand: the apps run with invariant globalization, so there is no en-IN culture data.
        var digits = Math.Abs(minor / 100).ToString(CultureInfo.InvariantCulture);
        var grouped = digits.Length <= 3 ? digits : digits[^3..];
        for (var end = digits.Length - 3; end > 0; end -= 2)
        {
            grouped = digits[Math.Max(0, end - 2)..end] + "," + grouped;
        }

        var paise = Math.Abs(minor % 100);
        return (minor < 0 ? "-₹" : "₹") + grouped + (paise == 0 ? "" : "." + paise.ToString("00", CultureInfo.InvariantCulture));
    }

    /// <summary>Splits an amount across lines by value; leftover paise go to the largest lines first.</summary>
    private static void Spread(IReadOnlyList<PriceLine> lines, long[] discounts, long amount)
    {
        var values = lines.Select(l => l.UnitPriceMinor * l.Quantity).ToArray();
        var total = values.Sum();
        if (total <= 0 || amount <= 0)
        {
            return;
        }

        long given = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            discounts[i] = (long)((decimal)values[i] * amount / total);
            given += discounts[i];
        }

        foreach (var i in Enumerable.Range(0, lines.Count).OrderByDescending(i => values[i]).ThenBy(i => i))
        {
            if (given == amount)
            {
                break;
            }

            if (discounts[i] < values[i])
            {
                discounts[i]++;
                given++;
            }
        }
    }

    /// <summary>Units sorted from dearest to cheapest, in blocks of buy+get; the last <c>get</c> units of each block are discounted.</summary>
    private static void BuyXGetY(IReadOnlyList<PriceLine> lines, long[] discounts, CouponTerms coupon)
    {
        var block = coupon.Buy + coupon.Get;
        if (coupon.Buy < 1 || coupon.Get < 1)
        {
            return;
        }

        var units = lines.SelectMany((l, i) => Enumerable.Repeat((Line: i, Price: l.UnitPriceMinor), l.Quantity))
            .OrderByDescending(u => u.Price).ThenBy(u => u.Line).ToList();
        for (var start = 0; start + block <= units.Count; start += block)
        {
            for (var k = start + coupon.Buy; k < start + block; k++)
            {
                discounts[units[k].Line] += units[k].Price * coupon.Value / 100;
            }
        }
    }
}
