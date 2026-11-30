using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Payments.Gateway;

namespace StyleStore.IntegrationTests;

/// <summary>POST /api/v1/checkout/sessions: re-pricing, GST, pincode, COD rules, 15-minute stock holds, Razorpay orders, idempotency.</summary>
public class CheckoutSessionTests
{
    private const string Sessions = "/api/v1/checkout/sessions";

    private static Task<JsonElement> Read(HttpResponseMessage response) => Shop.Read(response);

    /// <summary>A signed-in shopper with a saved address and one line (price ₹1,299) in the bag.</summary>
    private static async Task<(Browser Browser, Guid Address, Guid Variant)> ReadyAsync(Shop shop, int stock = 5, int quantity = 1, string pincode = "560038", long price = 129_900, Browser? browser = null)
    {
        browser ??= await shop.SignedInAsync();
        var variant = await shop.Variant(stock: stock);
        await shop.Exec("UPDATE catalog.variants SET price_minor = @p, compare_at_minor = @c WHERE id = @id", ("p", price), ("c", price + 50_000), ("id", variant));
        var address = await Read(await browser.PostAsync("/api/v1/account/addresses", new
        {
            name = "Asha Rao",
            phone = "9876543210",
            line1 = "12 3rd Cross",
            city = "Bengaluru",
            stateCode = "KA",
            pincode,
        }));
        var added = await browser.PostAsync("/api/v1/cart/items", new { variantId = variant, quantity });
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        return (browser, address.GetProperty("id").GetGuid(), variant);
    }

    private static Task<HttpResponseMessage> Start(Browser browser, object body, Guid? key = null) =>
        browser.SendAsync(HttpMethod.Post, Sessions, body, headers: new Dictionary<string, string> { ["Idempotency-Key"] = (key ?? Guid.NewGuid()).ToString() });

    [Fact]
    public async Task A_prepaid_session_fixes_server_prices_with_gst_holds_the_stock_and_creates_a_razorpay_order()
    {
        await using var shop = await Shop.CreateAsync();
        var (browser, address, variant) = await ReadyAsync(shop, quantity: 2);

        var response = await Start(browser, new { addressId = address, paymentMethod = "prepaid" });
        var session = await Read(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var totals = session.GetProperty("totals");
        Assert.Equal(259_800, totals.GetProperty("subtotalMinor").GetInt64());
        Assert.Equal(359_800, totals.GetProperty("mrpMinor").GetInt64());
        Assert.Equal(0, totals.GetProperty("shippingMinor").GetInt64());
        Assert.Equal(259_800, totals.GetProperty("totalMinor").GetInt64());
        // ₹1,299 a piece is under ₹2,500, so 5%: 259800 × 5 / 105 = 12371.4.
        var line = session.GetProperty("lines")[0];
        Assert.Equal(5m, line.GetProperty("taxRate").GetDecimal());
        Assert.Equal(12_371, totals.GetProperty("taxMinor").GetInt64());
        var razorpay = session.GetProperty("razorpay");
        Assert.Equal(FakePaymentGateway.FakeKeyId, razorpay.GetProperty("keyId").GetString());
        Assert.Equal(259_800, razorpay.GetProperty("amountMinor").GetInt64());
        Assert.StartsWith("+91", razorpay.GetProperty("prefill").GetProperty("contact").GetString());
        Assert.True(session.GetProperty("expiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(14));

        var sessionId = session.GetProperty("sessionId").GetGuid();
        Assert.Equal(2, await shop.Scalar<int>("SELECT reserved FROM inventory.stock WHERE variant_id = @v", ("v", variant)));
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM inventory.reservations WHERE checkout_session_id = @s AND status = 'active'", ("s", sessionId)));
        Assert.Equal(razorpay.GetProperty("orderId").GetString(), await shop.Scalar<string>(
            "SELECT provider_order_id FROM payments.payments WHERE checkout_session_id = @s AND status = 'created' AND amount_minor = 259800", ("s", sessionId)));
    }

    [Fact]
    public async Task The_same_key_replays_the_first_answer_and_a_different_body_with_it_is_a_conflict()
    {
        await using var shop = await Shop.CreateAsync();
        var (browser, address, _) = await ReadyAsync(shop);
        var key = Guid.NewGuid();

        var first = await Read(await Start(browser, new { addressId = address, paymentMethod = "prepaid" }, key));
        var again = await Start(browser, new { addressId = address, paymentMethod = "prepaid" }, key);
        var other = await Start(browser, new { addressId = address, paymentMethod = "cod" }, key);
        var noKey = await browser.PostAsync(Sessions, new { addressId = address, paymentMethod = "prepaid" });

        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Equal(first.GetProperty("sessionId").GetGuid(), (await Read(again)).GetProperty("sessionId").GetGuid());
        Assert.Equal("true", again.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        Assert.Equal("IDEMPOTENCY_CONFLICT", (await Read(other)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM orders.checkout_sessions"));
    }

    [Fact]
    public async Task A_total_that_changed_since_the_shopper_looked_is_price_changed_and_browser_prices_are_ignored()
    {
        await using var shop = await Shop.CreateAsync();
        var (browser, address, variant) = await ReadyAsync(shop);
        await shop.Exec("UPDATE catalog.variants SET price_minor = 149900, compare_at_minor = NULL WHERE id = @id", ("id", variant));

        var changed = await Start(browser, new { addressId = address, paymentMethod = "prepaid", expectedTotalMinor = 129_900, priceMinor = 100, totalMinor = 100 });
        var accepted = await Start(browser, new { addressId = address, paymentMethod = "prepaid", expectedTotalMinor = 149_900, totalMinor = 100 });

        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        var problem = await Read(changed);
        Assert.Equal("PRICE_CHANGED", problem.GetProperty("code").GetString());
        Assert.Equal(149_900, problem.GetProperty("totals").GetProperty("totalMinor").GetInt64());
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        Assert.Equal(149_900, (await Read(accepted)).GetProperty("razorpay").GetProperty("amountMinor").GetInt64());
    }

    [Fact]
    public async Task Two_shoppers_after_the_last_unit_at_the_same_moment_one_gets_it_and_the_other_hears_it_just_sold_out()
    {
        await using var shop = await Shop.CreateAsync();
        var (asha, ashaAddress, variant) = await ReadyAsync(shop, stock: 1);
        var ravi = await shop.SignedInAsync();
        shop.Api.Clock.Advance(TimeSpan.FromMinutes(1));
        var raviAddress = (await Read(await ravi.PostAsync("/api/v1/account/addresses", new
        {
            name = "Ravi K",
            phone = "9123456780",
            line1 = "4 MG Road",
            city = "Bengaluru",
            stateCode = "KA",
            pincode = "560001",
        }))).GetProperty("id").GetGuid();
        await ravi.PostAsync("/api/v1/cart/items", new { variantId = variant });

        var answers = await Task.WhenAll(
            Start(asha, new { addressId = ashaAddress, paymentMethod = "prepaid" }),
            Start(ravi, new { addressId = raviAddress, paymentMethod = "prepaid" }));

        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.Created);
        var loser = Assert.Single(answers, a => a.StatusCode == HttpStatusCode.Conflict);
        var problem = await Read(loser);
        Assert.Equal("OUT_OF_STOCK", problem.GetProperty("code").GetString());
        Assert.Contains("just sold out", problem.GetProperty("title").GetString());
        Assert.Equal(1, await shop.Scalar<int>("SELECT reserved FROM inventory.stock WHERE variant_id = @v", ("v", variant)));
        Assert.Equal(1, await shop.Scalar<int>("SELECT on_hand FROM inventory.stock WHERE variant_id = @v", ("v", variant)));
    }

    [Fact]
    public async Task An_unserviceable_pincode_blocks_checkout()
    {
        await using var shop = await Shop.CreateAsync();
        var (browser, address, _) = await ReadyAsync(shop, pincode: "900001");

        var response = await Start(browser, new { addressId = address, paymentMethod = "prepaid" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("PINCODE_NOT_SERVICEABLE", (await Read(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Cod_adds_the_fee_needs_no_razorpay_order_and_is_refused_above_the_limit_or_where_the_pincode_has_no_cod()
    {
        await using var shop = await Shop.CreateAsync();
        var (browser, address, _) = await ReadyAsync(shop);

        var cod = await Read(await Start(browser, new { addressId = address, paymentMethod = "cod" }));
        Assert.Equal(4_900, cod.GetProperty("totals").GetProperty("codFeeMinor").GetInt64());
        Assert.Equal(129_900 + 4_900, cod.GetProperty("totals").GetProperty("totalMinor").GetInt64());
        Assert.Equal(JsonValueKind.Null, cod.GetProperty("razorpay").ValueKind);
        Assert.False(cod.GetProperty("requiresConfirmation").GetBoolean());

        await shop.Exec("INSERT INTO platform.settings (key, value) VALUES ('cod', '{\"enabled\":true,\"maxOrderMinor\":100000,\"feeMinor\":4900,\"maxRefusedDeliveries\":2,\"maxOrdersPerPhonePerDay\":2,\"confirmAboveMinor\":null,\"confirmFirstOrder\":false}')");
        var tooBig = await Start(browser, new { addressId = address, paymentMethod = "cod" });
        Assert.Equal(HttpStatusCode.BadRequest, tooBig.StatusCode);
        var problem = await Read(tooBig);
        Assert.Equal("COD_NOT_AVAILABLE", problem.GetProperty("code").GetString());
        Assert.Equal("Cash on delivery is available on orders up to ₹1,000. Please pay online.", problem.GetProperty("title").GetString());

        await shop.Exec("DELETE FROM platform.settings WHERE key = 'cod'");
        var noCodAddress = (await Read(await browser.PostAsync("/api/v1/account/addresses", new
        {
            name = "Asha Rao",
            phone = "9876543210",
            line1 = "1 Lake View",
            city = "Bengaluru",
            stateCode = "KA",
            pincode = "560099",
        }))).GetProperty("id").GetGuid();
        var noCod = await Start(browser, new { addressId = noCodAddress, paymentMethod = "cod" });
        Assert.Equal("Cash on delivery isn't available for this pincode. Please pay online.", (await Read(noCod)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Big_cod_orders_wait_for_confirmation_when_the_owner_asks_for_it()
    {
        await using var shop = await Shop.CreateAsync();
        var (browser, address, _) = await ReadyAsync(shop);
        await shop.Exec("INSERT INTO platform.settings (key, value) VALUES ('cod', '{\"enabled\":true,\"maxOrderMinor\":500000,\"feeMinor\":0,\"maxRefusedDeliveries\":2,\"maxOrdersPerPhonePerDay\":2,\"confirmAboveMinor\":100000,\"confirmFirstOrder\":false}')");

        var cod = await Read(await Start(browser, new { addressId = address, paymentMethod = "cod" }));

        Assert.True(cod.GetProperty("requiresConfirmation").GetBoolean());
        Assert.Equal(0, cod.GetProperty("totals").GetProperty("codFeeMinor").GetInt64());
    }

    [Fact]
    public async Task Starting_again_gives_back_the_earlier_hold_first()
    {
        await using var shop = await Shop.CreateAsync();
        var (browser, address, variant) = await ReadyAsync(shop, quantity: 2);

        var first = (await Read(await Start(browser, new { addressId = address, paymentMethod = "prepaid" }))).GetProperty("sessionId").GetGuid();
        var second = await Start(browser, new { addressId = address, paymentMethod = "cod" });

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(2, await shop.Scalar<int>("SELECT reserved FROM inventory.stock WHERE variant_id = @v", ("v", variant)));
        Assert.Equal("expired", await shop.Scalar<string>("SELECT status FROM orders.checkout_sessions WHERE id = @s", ("s", first)));
        Assert.Equal("released", await shop.Scalar<string>("SELECT status FROM inventory.reservations WHERE checkout_session_id = @s", ("s", first)));
    }

    [Fact]
    public async Task When_razorpay_is_down_the_hold_is_given_back_and_the_same_key_can_try_again()
    {
        await using var shop = await Shop.CreateAsync();
        var (browser, address, variant) = await ReadyAsync(shop);
        var fake = shop.Api.Services.GetRequiredService<FakePaymentGateway>();
        var key = Guid.NewGuid();
        fake.Down = true;

        var down = await Start(browser, new { addressId = address, paymentMethod = "prepaid" }, key);
        fake.Down = false;
        var retry = await Start(browser, new { addressId = address, paymentMethod = "prepaid" }, key);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
        Assert.Equal("PAYMENT_UNAVAILABLE", (await Read(down)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal(1, await shop.Scalar<int>("SELECT reserved FROM inventory.stock WHERE variant_id = @v", ("v", variant)));
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM orders.checkout_sessions WHERE status = 'failed'"));
    }

    [Fact]
    public async Task Guests_an_empty_bag_a_sold_out_line_a_foreign_address_and_an_unknown_method_are_refused()
    {
        await using var shop = await Shop.CreateAsync();
        var guest = await Start(shop.Api.NewBrowser(), new { addressId = Guid.NewGuid(), paymentMethod = "prepaid" });
        Assert.Equal(HttpStatusCode.Unauthorized, guest.StatusCode);

        var empty = await shop.SignedInAsync();
        shop.Api.Clock.Advance(TimeSpan.FromMinutes(1));
        var emptyAnswer = await Start(empty, new { addressId = Guid.NewGuid(), paymentMethod = "prepaid" });
        Assert.Equal("Your bag is empty.", (await Read(emptyAnswer)).GetProperty("errors").GetProperty("cart")[0].GetString());

        var (browser, address, variant) = await ReadyAsync(shop);
        Assert.Equal(HttpStatusCode.BadRequest, (await Start(browser, new { addressId = address, paymentMethod = "bitcoin" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Start(browser, new { addressId = Guid.NewGuid(), paymentMethod = "prepaid" })).StatusCode);
        await shop.SetStock(variant, 0);
        var soldOut = await Start(browser, new { addressId = address, paymentMethod = "prepaid" });
        Assert.Equal(HttpStatusCode.Conflict, soldOut.StatusCode);
        Assert.Equal("OUT_OF_STOCK", (await Read(soldOut)).GetProperty("code").GetString());
    }
}
