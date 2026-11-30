using System.Net;
using System.Text.Json;
using StyleStore.Identity.Domain;

namespace StyleStore.IntegrationTests;

/// <summary>/api/v1/admin/coupons: list, create, pause and resume, usage report; owner only; every write audited.</summary>
[Collection(PostgresCollection.Name)]
public class AdminCouponsApiTests(PostgresFixture db)
{
    private const string Coupons = "/api/v1/admin/coupons";

    private static string NewCode(string prefix = "T") => prefix + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private async Task<Browser> SignedIn(AuthApi api, AdminRole role = AdminRole.Owner)
    {
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, role);
        var browser = api.NewBrowser();
        await browser.SignInAdminAsync(admin, api.Clock);
        return browser;
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        Assert.True(response.StatusCode == status, $"expected {(int)status}, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await Browser.ReadAsync(response);
    }

    [Fact]
    public async Task The_owner_creates_a_percent_code_it_is_listed_and_the_creation_is_audited()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var code = NewCode();

        var created = await Ok(await browser.PostAsync(Coupons, new
        {
            code = code.ToLowerInvariant(),
            kind = "percent",
            value = 10,
            maxDiscountMinor = 50_000,
            minCartMinor = 149_900,
            usageLimit = 100,
            perCustomerLimit = 1,
        }), HttpStatusCode.Created);
        var list = await Ok(await browser.GetAsync(Coupons));

        Assert.Equal(code, created.GetProperty("code").GetString());
        Assert.Equal("active", created.GetProperty("status").GetString());
        Assert.Equal("10% off up to ₹500 on orders of ₹1,499 or more", created.GetProperty("description").GetString());
        Assert.Contains(list.GetProperty("items").EnumerateArray(), c => c.GetProperty("code").GetString() == code);
        Assert.Equal(1L, await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM platform.audit_log WHERE action = 'coupon.created' AND entity_id = @code", ("code", code)));
    }

    [Fact]
    public async Task Buy_x_get_y_and_free_delivery_codes_are_created_with_their_rules()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);

        var bxgy = await Ok(await browser.PostAsync(Coupons, new { code = NewCode(), kind = "bxgy", value = 100, buy = 2, get = 1 }), HttpStatusCode.Created);
        var ship = await Ok(await browser.PostAsync(Coupons, new { code = NewCode(), kind = "free_shipping", value = 999 }), HttpStatusCode.Created);

        Assert.Equal("Buy 2 get 1 free", bxgy.GetProperty("description").GetString());
        Assert.Equal(2, bxgy.GetProperty("buy").GetInt32());
        Assert.Equal(0, ship.GetProperty("value").GetInt32());
        Assert.Equal("Free delivery", ship.GetProperty("description").GetString());
    }

    [Fact]
    public async Task Bad_input_and_duplicate_codes_are_validation_problems()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var code = NewCode();
        await Ok(await browser.PostAsync(Coupons, new { code, kind = "flat", value = 20_000 }), HttpStatusCode.Created);

        async Task<JsonElement> Errors(object body)
        {
            var response = await browser.PostAsync(Coupons, body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            return (await Browser.ReadAsync(response)).GetProperty("errors");
        }

        Assert.Equal("A coupon with this code already exists.", (await Errors(new { code, kind = "flat", value = 100 })).GetProperty("code")[0].GetString());
        Assert.True((await Errors(new { code = "x", kind = "flat", value = 100 })).TryGetProperty("code", out _));
        Assert.True((await Errors(new { code = NewCode(), kind = "percent", value = 95 })).TryGetProperty("value", out _));
        Assert.True((await Errors(new { code = NewCode(), kind = "bogus", value = 5 })).TryGetProperty("kind", out _));
        Assert.True((await Errors(new { code = NewCode(), kind = "bxgy", value = 100, buy = 0, get = 1 })).TryGetProperty("buy", out _));
        Assert.True((await Errors(new { code = NewCode(), kind = "flat", value = 1000, maxDiscountMinor = 500 })).TryGetProperty("maxDiscountMinor", out _));
        Assert.True((await Errors(new
        {
            code = NewCode(),
            kind = "flat",
            value = 1000,
            startsAt = DateTimeOffset.UtcNow.AddDays(2),
            endsAt = DateTimeOffset.UtcNow.AddDays(1),
        })).TryGetProperty("endsAt", out _));
    }

    [Fact]
    public async Task Pausing_stops_the_code_in_bags_resuming_brings_it_back_and_both_are_audited()
    {
        await using var shop = await Shop.CreateAsync();
        var admin = await AdminTestSupport.CreateAdminAsync(shop.ConnectionString, AdminRole.Owner);
        var adminBrowser = shop.Api.NewBrowser();
        await adminBrowser.SignInAdminAsync(admin, shop.Api.Clock);
        var code = NewCode();
        await Ok(await adminBrowser.PostAsync(Coupons, new { code, kind = "flat", value = 10_000 }), HttpStatusCode.Created);

        var shopper = shop.Api.NewBrowser();
        await shopper.PostAsync("/api/v1/cart/items", new { variantId = await shop.Variant() });
        Assert.Equal(HttpStatusCode.OK, (await shopper.PostAsync("/api/v1/cart/coupon", new { code })).StatusCode);

        var paused = await Ok(await adminBrowser.PatchAsync($"{Coupons}/{code}", new { isActive = false }));
        var inBag = await Shop.Read(await shopper.GetAsync("/api/v1/cart"));
        var resumed = await Ok(await adminBrowser.PatchAsync($"{Coupons}/{code.ToLowerInvariant()}", new { isActive = true }));

        Assert.Equal("paused", paused.GetProperty("status").GetString());
        Assert.Equal("This code isn't valid", inBag.GetProperty("coupon").GetProperty("error").GetString());
        Assert.Equal("active", resumed.GetProperty("status").GetString());
        Assert.Equal(2L, await shop.Scalar<long>(
            "SELECT count(*) FROM platform.audit_log WHERE action IN ('coupon.paused', 'coupon.resumed') AND entity_id = @code", ("code", code)));
        Assert.Equal(HttpStatusCode.NotFound, (await adminBrowser.PatchAsync($"{Coupons}/NOSUCHCODE", new { isActive = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await adminBrowser.PatchAsync($"{Coupons}/{code}", new { })).StatusCode);
    }

    [Fact]
    public async Task The_usage_report_totals_the_discount_and_lists_orders_newest_first()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var code = NewCode();
        await Ok(await browser.PostAsync(Coupons, new { code, kind = "flat", value = 10_000 }), HttpStatusCode.Created);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            """
            INSERT INTO pricing.coupon_redemptions (code, customer_id, order_id, discount_minor, redeemed_at) VALUES
              (@code, gen_random_uuid(), @first, 10000, now() - interval '1 hour'),
              (@code, gen_random_uuid(), @second, 7000, now());
            UPDATE pricing.coupons SET used_count = 2 WHERE code = @code;
            """, ("code", code), ("first", first), ("second", second));

        var usage = await Ok(await browser.GetAsync($"{Coupons}/{code}/usage"));

        Assert.Equal(2, usage.GetProperty("usedCount").GetInt32());
        Assert.Equal(17_000, usage.GetProperty("discountTotalMinor").GetInt64());
        Assert.Equal(new[] { second, first }, usage.GetProperty("orders").EnumerateArray().Select(o => o.GetProperty("orderId").GetGuid()));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"{Coupons}/NOSUCHCODE/usage")).StatusCode);
    }

    [Fact]
    public async Task Only_roles_with_commerce_write_may_use_the_coupons_api()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var merchandiser = await SignedIn(api, AdminRole.Merchandiser);
        var anonymous = api.NewBrowser();

        Assert.Equal(HttpStatusCode.Forbidden, (await merchandiser.GetAsync(Coupons)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await merchandiser.PostAsync(Coupons, new { code = NewCode(), kind = "flat", value = 100 })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Coupons)).StatusCode);
    }
}
