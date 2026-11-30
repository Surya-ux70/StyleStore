using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Orders.Checkout;
using StyleStore.Payments.Gateway;
using StyleStore.Persistence;

namespace StyleStore.IntegrationTests;

/// <summary>
/// POST /api/v1/checkout/sessions/{id}/confirm and the FinalizeCheckout job: exactly one order per checkout whichever way the
/// payment is confirmed, stock committed, bag emptied, coupon counted, refunds when the stock is gone.
/// </summary>
public class ConfirmCheckoutTests
{
    private static Task<JsonElement> Read(HttpResponseMessage response) => Shop.Read(response);

    private static Dictionary<string, string> Key(Guid? key = null) => new() { ["Idempotency-Key"] = (key ?? Guid.NewGuid()).ToString() };

    private sealed record Started(Browser Browser, Guid Variant, Guid Session, string? RazorpayOrder, JsonElement Body);

    /// <summary>A signed-in shopper with an address and <paramref name="quantity"/> of one variant (₹1,299) in the bag, checkout started.</summary>
    private static async Task<Started> StartAsync(Shop shop, string method = "prepaid", int stock = 5, int quantity = 1, string? coupon = null)
    {
        var browser = await shop.SignedInAsync();
        var variant = await shop.Variant(stock: stock);
        await shop.Exec("UPDATE catalog.variants SET price_minor = 129900, compare_at_minor = NULL WHERE id = @id", ("id", variant));
        var address = (await Read(await browser.PostAsync("/api/v1/account/addresses", new
        {
            name = "Asha Rao",
            phone = "9876543210",
            line1 = "12 3rd Cross",
            city = "Bengaluru",
            stateCode = "KA",
            pincode = "560038",
        }))).GetProperty("id").GetGuid();
        await browser.PostAsync("/api/v1/cart/items", new { variantId = variant, quantity });
        if (coupon is not null)
        {
            Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync("/api/v1/cart/coupon", new { code = coupon })).StatusCode);
        }

        var response = await browser.SendAsync(HttpMethod.Post, "/api/v1/checkout/sessions", new { addressId = address, paymentMethod = method }, headers: Key());
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await Read(response);
        var razorpay = body.GetProperty("razorpay");
        return new Started(browser, variant, body.GetProperty("sessionId").GetGuid(), razorpay.ValueKind == JsonValueKind.Null ? null : razorpay.GetProperty("orderId").GetString(), body);
    }

    private static Task<HttpResponseMessage> Confirm(Started started, object body, Guid? key = null) =>
        started.Browser.SendAsync(HttpMethod.Post, $"/api/v1/checkout/sessions/{started.Session}/confirm", body, headers: Key(key));

    private static object Widget(Shop shop, Started started, string method = "upi", long? amount = null)
    {
        var (paymentId, signature) = shop.Api.Services.GetRequiredService<FakePaymentGateway>().Pay(started.RazorpayOrder!, method: method, amountMinor: amount);
        return new { razorpayOrderId = started.RazorpayOrder, razorpayPaymentId = paymentId, razorpaySignature = signature };
    }

    private static async Task RunFinalizeJob(Shop shop, Guid session, string? paymentId)
    {
        using var scope = shop.Api.Services.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<FinalizeCheckoutHandler>();
        await handler.HandleAsync(new JobContext(Guid.NewGuid(), JsonSerializer.Serialize(new { sessionId = session, providerPaymentId = paymentId }), 1), default);
    }

    [Theory]
    [InlineData("upi")]
    [InlineData("card")]
    public async Task A_paid_checkout_becomes_one_order_with_snapshots_committed_stock_and_an_empty_bag(string method)
    {
        await using var shop = await Shop.CreateAsync();
        var started = await StartAsync(shop, quantity: 2);

        var response = await Confirm(started, Widget(shop, started, method));
        var answer = await Read(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var number = answer.GetProperty("orderNumber").GetString()!;
        Assert.Matches("^SS-[0-9]{6,}$", number);
        Assert.Equal("confirmed", answer.GetProperty("status").GetString());

        var orderId = await shop.Scalar<Guid>("SELECT id FROM orders.orders WHERE number = @n", ("n", number));
        Assert.Equal(259_800L, await shop.Scalar<long>("SELECT total_minor FROM orders.orders WHERE id = @o", ("o", orderId)));
        Assert.Equal(12_371L, await shop.Scalar<long>("SELECT tax_minor FROM orders.orders WHERE id = @o", ("o", orderId)));
        Assert.True(await shop.Scalar<bool>("SELECT shipping_address ->> 'pincode' = '560038' FROM orders.orders WHERE id = @o", ("o", orderId)));
        Assert.Equal(2, await shop.Scalar<int>("SELECT quantity FROM orders.order_items WHERE order_id = @o AND variant_id = @v", ("o", orderId), ("v", started.Variant)));
        Assert.Equal(3, await shop.Scalar<int>("SELECT on_hand FROM inventory.stock WHERE variant_id = @v", ("v", started.Variant)));
        Assert.Equal(0, await shop.Scalar<int>("SELECT reserved FROM inventory.stock WHERE variant_id = @v", ("v", started.Variant)));
        Assert.Equal("committed", await shop.Scalar<string>("SELECT status FROM inventory.reservations WHERE checkout_session_id = @s", ("s", started.Session)));
        Assert.Empty((await Read(await started.Browser.GetAsync("/api/v1/cart"))).GetProperty("lines").EnumerateArray());
        Assert.True(await shop.Scalar<bool>(
            "SELECT status = 'captured' AND order_id = @o AND method = @m FROM payments.payments WHERE checkout_session_id = @s", ("o", orderId), ("m", method), ("s", started.Session)));
        Assert.Equal("completed", await shop.Scalar<string>("SELECT status FROM orders.checkout_sessions WHERE id = @s", ("s", started.Session)));
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM orders.order_events WHERE order_id = @o AND from_status IS NULL AND to_status = 'confirmed' AND actor = 'customer'", ("o", orderId)));
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM platform.outbox_messages WHERE type = 'OrderPlaced' AND payload ->> 'number' = @n", ("n", number)));
    }

    [Fact]
    public async Task Confirming_twice_still_makes_exactly_one_order()
    {
        await using var shop = await Shop.CreateAsync();
        var started = await StartAsync(shop);
        var widget = Widget(shop, started);
        var key = Guid.NewGuid();

        var answers = await Task.WhenAll(Confirm(started, widget), Confirm(started, widget));
        var replay = await Confirm(started, widget, key);
        var replayAgain = await Confirm(started, widget, key);

        var numbers = new List<string?>();
        foreach (var answer in answers.Append(replay).Append(replayAgain))
        {
            if (answer.StatusCode == HttpStatusCode.OK)
            {
                numbers.Add((await Read(answer)).GetProperty("orderNumber").GetString());
            }
        }

        Assert.NotEmpty(numbers);
        Assert.Single(numbers.Distinct());
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal(4, await shop.Scalar<int>("SELECT on_hand FROM inventory.stock WHERE variant_id = @v", ("v", started.Variant)));
    }

    [Fact]
    public async Task When_the_browser_never_comes_back_the_webhook_job_creates_the_order_and_a_late_confirm_finds_it()
    {
        await using var shop = await Shop.CreateAsync();
        var started = await StartAsync(shop);
        var (paymentId, signature) = shop.Api.Services.GetRequiredService<FakePaymentGateway>().Pay(started.RazorpayOrder!);

        await RunFinalizeJob(shop, started.Session, paymentId);
        var late = await Read(await Confirm(started, new { razorpayOrderId = started.RazorpayOrder, razorpayPaymentId = paymentId, razorpaySignature = signature }));

        var number = await shop.Scalar<string>("SELECT number FROM orders.orders WHERE checkout_session_id = @s", ("s", started.Session));
        Assert.Equal(number, late.GetProperty("orderNumber").GetString());
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal("razorpay", await shop.Scalar<string>("SELECT actor FROM orders.order_events"));
    }

    [Fact]
    public async Task A_wrong_signature_or_order_is_refused_and_makes_no_order()
    {
        await using var shop = await Shop.CreateAsync();
        var started = await StartAsync(shop);
        var (paymentId, _) = shop.Api.Services.GetRequiredService<FakePaymentGateway>().Pay(started.RazorpayOrder!);

        var forged = await Confirm(started, new { razorpayOrderId = started.RazorpayOrder, razorpayPaymentId = paymentId, razorpaySignature = new string('a', 64) });
        var otherOrder = await Confirm(started, new { razorpayOrderId = "order_someone_else", razorpayPaymentId = paymentId, razorpaySignature = Signatures.Hmac(FakePaymentGateway.KeySecret, $"order_someone_else|{paymentId}") });

        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal("PAYMENT_VERIFICATION_FAILED", (await Read(forged)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, otherOrder.StatusCode);
        Assert.Equal(0L, await shop.Scalar<long>("SELECT count(*) FROM orders.orders"));
    }

    [Fact]
    public async Task A_payment_razorpay_does_not_report_as_captured_for_the_full_amount_waits_and_queues_the_job()
    {
        await using var shop = await Shop.CreateAsync();
        var started = await StartAsync(shop);

        var response = await Confirm(started, Widget(shop, started, amount: 100));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("pending", (await Read(response)).GetProperty("status").GetString());
        Assert.Equal(0L, await shop.Scalar<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM platform.jobs WHERE type = 'FinalizeCheckout' AND dedupe_key = @k", ("k", SharedJobs.FinalizeDedupeKey(started.Session))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunFinalizeJob(shop, started.Session, null));
    }

    [Fact]
    public async Task Cod_confirms_without_payment_and_waits_for_the_customer_when_the_policy_asks()
    {
        await using var shop = await Shop.CreateAsync();
        var plain = await StartAsync(shop, method: "cod");
        var confirmed = await Read(await Confirm(plain, new { }));
        Assert.Equal("confirmed", confirmed.GetProperty("status").GetString());
        Assert.Equal(4_900L, await shop.Scalar<long>("SELECT cod_fee_minor FROM orders.orders WHERE number = @n", ("n", confirmed.GetProperty("orderNumber").GetString())));

        shop.Api.Clock.Advance(TimeSpan.FromMinutes(1));
        await shop.Exec("INSERT INTO platform.settings (key, value) VALUES ('cod', '{\"enabled\":true,\"maxOrderMinor\":500000,\"feeMinor\":0,\"maxRefusedDeliveries\":2,\"maxOrdersPerPhonePerDay\":5,\"confirmAboveMinor\":null,\"confirmFirstOrder\":true}')");
        var first = await StartAsync(shop, method: "cod");
        var held = await Read(await Confirm(first, new { }));
        Assert.Equal("awaiting_confirmation", held.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Paid_after_the_hold_ran_out_and_the_stock_went_elsewhere_is_refunded_in_full()
    {
        await using var shop = await Shop.CreateAsync();
        var started = await StartAsync(shop, stock: 1);
        var widget = Widget(shop, started);
        // The hold ran out and was released, then someone else bought the last unit.
        await shop.Exec("UPDATE orders.checkout_sessions SET status = 'expired' WHERE id = @s", ("s", started.Session));
        await shop.Exec("UPDATE inventory.reservations SET status = 'released' WHERE checkout_session_id = @s", ("s", started.Session));
        await shop.Exec("UPDATE inventory.stock SET reserved = 0, on_hand = 0 WHERE variant_id = @v", ("v", started.Variant));

        var response = await Confirm(started, widget);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await Read(response);
        Assert.Equal("CHECKOUT_EXPIRED", problem.GetProperty("code").GetString());
        Assert.Contains("refunded in full", problem.GetProperty("title").GetString());
        Assert.Equal(0L, await shop.Scalar<long>("SELECT count(*) FROM orders.orders"));
        Assert.Single(shop.Api.Services.GetRequiredService<FakePaymentGateway>().Refunds);
        Assert.Equal(129_900L, await shop.Scalar<long>("SELECT amount_minor FROM payments.refunds"));
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM platform.outbox_messages WHERE type = 'CheckoutRefunded'"));

        // Razorpay's webhook for the same payment arrives later: still no order and no second refund.
        await RunFinalizeJob(shop, started.Session, null);
        Assert.Single(shop.Api.Services.GetRequiredService<FakePaymentGateway>().Refunds);
        Assert.Equal(0L, await shop.Scalar<long>("SELECT count(*) FROM orders.orders"));
    }

    [Fact]
    public async Task Paid_after_the_hold_ran_out_while_the_stock_is_still_there_still_becomes_an_order()
    {
        await using var shop = await Shop.CreateAsync();
        var started = await StartAsync(shop, stock: 3);
        await shop.Exec("UPDATE orders.checkout_sessions SET status = 'expired' WHERE id = @s", ("s", started.Session));
        await shop.Exec("UPDATE inventory.reservations SET status = 'released' WHERE checkout_session_id = @s", ("s", started.Session));
        await shop.Exec("UPDATE inventory.stock SET reserved = 0 WHERE variant_id = @v", ("v", started.Variant));

        var response = await Confirm(started, Widget(shop, started));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, await shop.Scalar<int>("SELECT on_hand FROM inventory.stock WHERE variant_id = @v", ("v", started.Variant)));
        Assert.Equal(0, await shop.Scalar<int>("SELECT reserved FROM inventory.stock WHERE variant_id = @v", ("v", started.Variant)));
    }

    [Fact]
    public async Task The_coupon_use_is_counted_once_with_the_order()
    {
        await using var shop = await Shop.CreateAsync();
        await shop.Exec("INSERT INTO pricing.coupons (code, kind, value) VALUES ('SAVE10', 'percent', 10)");
        var started = await StartAsync(shop, coupon: "SAVE10");
        Assert.Equal(12_990, started.Body.GetProperty("totals").GetProperty("discountMinor").GetInt64());

        var number = (await Read(await Confirm(started, Widget(shop, started)))).GetProperty("orderNumber").GetString();

        Assert.Equal(1, await shop.Scalar<int>("SELECT used_count FROM pricing.coupons WHERE code = 'SAVE10'"));
        Assert.Equal(12_990L, await shop.Scalar<long>(
            "SELECT r.discount_minor FROM pricing.coupon_redemptions r JOIN orders.orders o ON o.id = r.order_id WHERE o.number = @n", ("n", number)));
        Assert.Equal("SAVE10", await shop.Scalar<string>("SELECT coupon_code FROM orders.orders WHERE number = @n", ("n", number)));
    }

    [Fact]
    public async Task Another_customers_checkout_is_not_found_and_the_key_is_required()
    {
        await using var shop = await Shop.CreateAsync();
        var started = await StartAsync(shop);
        var stranger = await shop.SignedInAsync();

        var foreign = await stranger.SendAsync(HttpMethod.Post, $"/api/v1/checkout/sessions/{started.Session}/confirm", new { }, headers: Key());
        var noKey = await started.Browser.PostAsync($"/api/v1/checkout/sessions/{started.Session}/confirm", new { });

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
    }
}
