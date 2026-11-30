using System.Net;
using System.Text.Json;

namespace StyleStore.IntegrationTests;

/// <summary>POST and DELETE /api/v1/cart/coupon, and the delivery fee rule (platform.settings "shipping") in the bag totals.</summary>
public class CartCouponTests
{
    private static Task<JsonElement> Read(HttpResponseMessage response) => Shop.Read(response);

    private static async Task<(Shop Shop, Browser Browser, Guid Variant)> BagWorth(long priceMinor, int quantity = 1)
    {
        var shop = await Shop.CreateAsync();
        var variant = await shop.Variant();
        await shop.Exec("UPDATE catalog.variants SET price_minor = @p, compare_at_minor = NULL WHERE id = @id", ("p", priceMinor), ("id", variant));
        var browser = shop.Api.NewBrowser();
        await browser.PostAsync("/api/v1/cart/items", new { variantId = variant, quantity });
        return (shop, browser, variant);
    }

    private static Task AddCoupon(Shop shop, string code, string kind, int value, string extra = "", string values = "") =>
        shop.Exec($"INSERT INTO pricing.coupons (code, kind, value{extra}) VALUES (@code, @kind, @value{values})", ("code", code), ("kind", kind), ("value", value));

    [Fact]
    public async Task Below_the_threshold_the_bag_shows_the_fee_and_how_much_more_makes_delivery_free()
    {
        var (shop, browser, _) = await BagWorth(59_900);
        await using var _shop = shop;

        var cart = await Read(await browser.GetAsync("/api/v1/cart"));

        Assert.Equal(7_900, cart.GetProperty("totals").GetProperty("shippingMinor").GetInt64());
        Assert.Equal(67_800, cart.GetProperty("totals").GetProperty("totalMinor").GetInt64());
        Assert.Equal(99_900, cart.GetProperty("freeShipping").GetProperty("thresholdMinor").GetInt64());
        Assert.Equal(40_000, cart.GetProperty("freeShipping").GetProperty("remainingMinor").GetInt64());
    }

    [Fact]
    public async Task The_owner_changes_the_delivery_rule_in_settings_and_the_bag_follows()
    {
        var (shop, browser, _) = await BagWorth(59_900);
        await using var _shop = shop;
        await shop.Exec("INSERT INTO platform.settings (key, value) VALUES ('shipping', '{\"freeAboveMinor\": 49900, \"feeMinor\": 4900}')");

        var cart = await Read(await browser.GetAsync("/api/v1/cart"));

        Assert.Equal(0, cart.GetProperty("totals").GetProperty("shippingMinor").GetInt64());
        Assert.Equal(0, cart.GetProperty("freeShipping").GetProperty("remainingMinor").GetInt64());
    }

    [Fact]
    public async Task A_percent_code_is_saved_case_insensitively_and_shown_with_its_saving()
    {
        var (shop, browser, _) = await BagWorth(200_000);
        await using var _shop = shop;
        await AddCoupon(shop, "SAVE10", "percent", 10, ", max_discount_minor", ", 15000");

        var response = await browser.PostAsync("/api/v1/cart/coupon", new { code = " save10 " });
        var cart = await Read(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var coupon = cart.GetProperty("coupon");
        Assert.Equal("SAVE10", coupon.GetProperty("code").GetString());
        Assert.Equal(15_000, coupon.GetProperty("discountMinor").GetInt64());
        Assert.Equal("10% off up to ₹150", coupon.GetProperty("description").GetString());
        Assert.Equal(JsonValueKind.Null, coupon.GetProperty("error").ValueKind);
        var totals = cart.GetProperty("totals");
        Assert.Equal(15_000, totals.GetProperty("couponDiscountMinor").GetInt64());
        Assert.Equal(185_000, totals.GetProperty("totalMinor").GetInt64());
        Assert.Equal("SAVE10", await shop.Scalar<string>("SELECT coupon_code FROM cart.carts"));
    }

    [Fact]
    public async Task Unknown_paused_expired_and_used_up_codes_are_refused_and_not_saved()
    {
        var (shop, browser, _) = await BagWorth(200_000);
        await using var _shop = shop;
        await AddCoupon(shop, "PAUSED", "flat", 10_000, ", is_active", ", false");
        await AddCoupon(shop, "OLD", "flat", 10_000, ", ends_at", ", now() - interval '1 day'");
        await AddCoupon(shop, "SOON", "flat", 10_000, ", starts_at", ", now() + interval '1 day'");
        await AddCoupon(shop, "GONE", "flat", 10_000, ", usage_limit, used_count", ", 5, 5");

        async Task<string?> Refusal(string code)
        {
            var response = await browser.PostAsync("/api/v1/cart/coupon", new { code });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = await Read(response);
            Assert.Equal("COUPON_INVALID", problem.GetProperty("code").GetString());
            return problem.GetProperty("title").GetString();
        }

        Assert.Equal("This code isn't valid", await Refusal("NOPE"));
        Assert.Equal("This code isn't valid", await Refusal("!!"));
        Assert.Equal("This code isn't valid", await Refusal("PAUSED"));
        Assert.Equal("This code has expired", await Refusal("OLD"));
        Assert.Equal("This code isn't active yet", await Refusal("SOON"));
        Assert.Equal("This code has been fully used", await Refusal("GONE"));
        Assert.True(await shop.Scalar<bool>("SELECT coupon_code IS NULL FROM cart.carts"));
    }

    [Fact]
    public async Task A_code_below_its_minimum_is_kept_and_starts_working_once_the_bag_is_big_enough()
    {
        var (shop, browser, variant) = await BagWorth(100_000);
        await using var _shop = shop;
        await AddCoupon(shop, "BIG200", "flat", 20_000, ", min_cart_minor", ", 150000");

        var small = await Read(await browser.PostAsync("/api/v1/cart/coupon", new { code = "BIG200" }));
        Assert.Equal("Add ₹500 more to use BIG200", small.GetProperty("coupon").GetProperty("error").GetString());
        Assert.Equal(0, small.GetProperty("totals").GetProperty("couponDiscountMinor").GetInt64());

        var big = await Read(await browser.PostAsync("/api/v1/cart/items", new { variantId = variant }));
        Assert.Equal(20_000, big.GetProperty("totals").GetProperty("couponDiscountMinor").GetInt64());
        Assert.Equal(JsonValueKind.Null, big.GetProperty("coupon").GetProperty("error").ValueKind);
    }

    [Fact]
    public async Task A_customer_who_used_up_their_share_of_a_code_is_refused()
    {
        var (shop, browser, _) = await BagWorth(200_000);
        await using var _shop = shop;
        var customer = (await browser.SignInAsync(Shop.NewPhone())).GetProperty("id").GetGuid();
        await AddCoupon(shop, "ONCE", "percent", 10, ", per_customer_limit", ", 1");
        await shop.Exec(
            "INSERT INTO pricing.coupon_redemptions (code, customer_id, order_id, discount_minor) VALUES ('ONCE', @c, gen_random_uuid(), 100)", ("c", customer));

        var response = await browser.PostAsync("/api/v1/cart/coupon", new { code = "ONCE" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("You've already used this code", (await Read(response)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task A_free_delivery_code_removes_the_fee_and_removing_the_code_brings_it_back()
    {
        var (shop, browser, _) = await BagWorth(50_000);
        await using var _shop = shop;
        await AddCoupon(shop, "SHIPFREE", "free_shipping", 0);

        var applied = await Read(await browser.PostAsync("/api/v1/cart/coupon", new { code = "SHIPFREE" }));
        var removed = await Read(await browser.SendAsync(HttpMethod.Delete, "/api/v1/cart/coupon"));

        Assert.Equal(0, applied.GetProperty("totals").GetProperty("shippingMinor").GetInt64());
        Assert.True(applied.GetProperty("coupon").GetProperty("freeShipping").GetBoolean());
        Assert.Equal(JsonValueKind.Null, removed.GetProperty("coupon").ValueKind);
        Assert.Equal(7_900, removed.GetProperty("totals").GetProperty("shippingMinor").GetInt64());
    }

    [Fact]
    public async Task A_code_needs_a_bag_and_a_saved_code_that_later_expires_shows_why_it_stopped()
    {
        await using var shop = await Shop.CreateAsync();
        await AddCoupon(shop, "SAVE10", "percent", 10);
        var empty = await shop.Api.NewBrowser().PostAsync("/api/v1/cart/coupon", new { code = "SAVE10" });
        Assert.Equal("Add something to your bag first", (await Read(empty)).GetProperty("title").GetString());

        var browser = shop.Api.NewBrowser();
        await browser.PostAsync("/api/v1/cart/items", new { variantId = await shop.Variant() });
        await browser.PostAsync("/api/v1/cart/coupon", new { code = "SAVE10" });
        await shop.Exec("UPDATE pricing.coupons SET ends_at = now() - interval '1 minute', starts_at = NULL");

        var cart = await Read(await browser.GetAsync("/api/v1/cart"));
        Assert.Equal("This code has expired", cart.GetProperty("coupon").GetProperty("error").GetString());
        Assert.Equal(0, cart.GetProperty("totals").GetProperty("couponDiscountMinor").GetInt64());
    }
}
