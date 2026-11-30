using StyleStore.Persistence;
using StyleStore.Pricing;
using StyleStore.Pricing.Domain;

namespace StyleStore.UnitTests;

public class PriceCalculatorTests
{
    private static readonly ShippingSettings Shipping = new(99_900, 7_900);
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly Guid C = Guid.NewGuid();

    private static PriceLine Line(Guid id, long price, int quantity = 1) => new(id, quantity, price);

    [Fact]
    public void Without_a_coupon_the_fee_applies_below_the_threshold_and_not_at_or_above_it()
    {
        var below = PriceCalculator.Calculate([Line(A, 99_800)], null, Shipping);
        var at = PriceCalculator.Calculate([Line(A, 99_900)], null, Shipping);

        Assert.Equal(7_900, below.ShippingMinor);
        Assert.Equal(107_700, below.TotalMinor);
        Assert.Equal(100, below.FreeShippingRemainingMinor);
        Assert.Equal(0, at.ShippingMinor);
        Assert.Equal(0, at.FreeShippingRemainingMinor);
        Assert.Equal(99_900, at.FreeShippingThresholdMinor);
    }

    [Fact]
    public void An_empty_bag_has_no_fee_and_a_zero_threshold_means_delivery_is_always_free()
    {
        Assert.Equal(0, PriceCalculator.Calculate([], null, Shipping).ShippingMinor);
        var free = PriceCalculator.Calculate([Line(A, 10_000)], null, new ShippingSettings(0, 7_900));
        Assert.Equal(0, free.ShippingMinor);
        Assert.Null(free.FreeShippingThresholdMinor);
    }

    [Fact]
    public void Percent_rounds_down_respects_the_cap_and_splits_across_lines_to_the_exact_paisa()
    {
        var lines = new[] { Line(A, 33_333), Line(B, 33_333, 2), Line(C, 1) };

        var uncapped = PriceCalculator.Calculate(lines, new CouponTerms("SAVE15", CouponKinds.Percent, 15, null, null), Shipping);
        var capped = PriceCalculator.Calculate(lines, new CouponTerms("SAVE15", CouponKinds.Percent, 15, null, 5_000), Shipping);

        Assert.Equal(100_000, uncapped.SubtotalMinor);
        Assert.Equal(15_000, uncapped.DiscountMinor);
        Assert.Equal(15_000, uncapped.LineDiscounts.Sum(d => d.DiscountMinor));
        Assert.Equal(5_000, capped.DiscountMinor);
        Assert.Equal(5_000, capped.LineDiscounts.Sum(d => d.DiscountMinor));
        Assert.All(capped.LineDiscounts, d => Assert.True(d.DiscountMinor >= 0));
        // After the discount the bag is under the threshold, so the fee applies.
        Assert.Equal(7_900, uncapped.ShippingMinor);
        Assert.Equal(100_000 - 15_000 + 7_900, uncapped.TotalMinor);
    }

    [Fact]
    public void Flat_never_takes_more_than_the_bag()
    {
        var result = PriceCalculator.Calculate([Line(A, 30_000)], new CouponTerms("FLAT500", CouponKinds.Flat, 50_000, null, null), Shipping);

        Assert.Equal(30_000, result.DiscountMinor);
        Assert.Equal(7_900, result.TotalMinor);
    }

    [Fact]
    public void Free_shipping_removes_the_fee_and_the_progress()
    {
        var result = PriceCalculator.Calculate([Line(A, 20_000)], new CouponTerms("SHIPFREE", CouponKinds.FreeShipping, 0, null, null), Shipping);

        Assert.Equal(0, result.ShippingMinor);
        Assert.Equal(0, result.FreeShippingRemainingMinor);
        Assert.True(result.Coupon!.FreeShipping);
        Assert.Equal("Free delivery", result.Coupon.Description);
    }

    [Fact]
    public void Buy_two_get_one_makes_the_cheapest_unit_of_every_three_free()
    {
        var coupon = new CouponTerms("B2G1", CouponKinds.BuyXGetY, 100, null, null, Buy: 2, Get: 1);
        var lines = new[] { Line(A, 150_000), Line(B, 90_000, 2), Line(C, 50_000, 2) };

        var result = PriceCalculator.Calculate(lines, coupon, Shipping);

        // Units by price: 1500, 900, 900 | 500, 500 -> one full block; its cheapest unit (900) is free.
        Assert.Equal(90_000, result.DiscountMinor);
        Assert.Equal(90_000, result.LineDiscounts.Single(d => d.VariantId == B).DiscountMinor);
        Assert.Equal("Buy 2 get 1 free", result.Coupon!.Description);
    }

    [Fact]
    public void Buy_x_get_y_with_too_few_items_gives_nothing_and_says_so()
    {
        var coupon = new CouponTerms("B2G1", CouponKinds.BuyXGetY, 50, null, null, Buy: 2, Get: 1);

        var result = PriceCalculator.Calculate([Line(A, 10_000, 2)], coupon, Shipping);

        Assert.Equal(0, result.DiscountMinor);
        Assert.Equal("Add 3 items to use B2G1", result.Coupon!.Error);
        Assert.Equal("Buy 2 get 1 at 50% off", result.Coupon.Description);
    }

    [Fact]
    public void Below_the_minimum_the_code_stays_valid_but_gives_nothing_and_says_how_much_more_is_needed()
    {
        var coupon = new CouponTerms("SAVE10", CouponKinds.Percent, 10, 149_900, 50_000);

        var result = PriceCalculator.Calculate([Line(A, 119_900)], coupon, Shipping);

        Assert.True(result.Coupon!.Valid);
        Assert.Equal(0, result.DiscountMinor);
        Assert.Equal("Add ₹300 more to use SAVE10", result.Coupon.Error);
        Assert.Equal("10% off up to ₹500 on orders of ₹1,499 or more", result.Coupon.Description);
    }

    [Fact]
    public void A_code_that_cannot_be_used_is_marked_invalid_and_gives_nothing()
    {
        var result = PriceCalculator.Calculate([Line(A, 200_000)], new CouponTerms("OLD", CouponKinds.Flat, 10_000, null, null), Shipping, "This code has expired");

        Assert.False(result.Coupon!.Valid);
        Assert.Equal(0, result.DiscountMinor);
        Assert.Equal("This code has expired", result.Coupon.Error);
    }

    [Theory]
    [InlineData(149_900, "₹1,499")]
    [InlineData(1_00_00_000, "₹1,00,000")]
    [InlineData(150, "₹1.50")]
    public void Rupees_use_indian_grouping(long minor, string expected) => Assert.Equal(expected, PriceCalculator.Rupees(minor));
}
