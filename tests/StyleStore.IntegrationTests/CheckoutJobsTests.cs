using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Cart;
using StyleStore.Orders.Jobs;
using StyleStore.Payments.Gateway;
using StyleStore.Persistence;

namespace StyleStore.IntegrationTests;

/// <summary>The checkout jobs: ReleaseExpiredReservations, ReconcilePayments, CancelUnconfirmedCod and CleanupExpiredCarts.</summary>
public class CheckoutJobsTests
{
    private static Task<JsonElement> Read(HttpResponseMessage response) => Shop.Read(response);

    private static async Task<(Browser Browser, Guid Variant, Guid Session, string? RazorpayOrder)> StartAsync(Shop shop, string method = "prepaid", int stock = 5, int quantity = 1, int offset = 0)
    {
        var browser = await shop.SignedInAsync();
        var variant = await shop.Variant(offset, stock);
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
        var response = await browser.SendAsync(HttpMethod.Post, "/api/v1/checkout/sessions", new { addressId = address, paymentMethod = method },
            headers: new Dictionary<string, string> { ["Idempotency-Key"] = Guid.NewGuid().ToString() });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await Read(response);
        var razorpay = body.GetProperty("razorpay");
        return (browser, variant, body.GetProperty("sessionId").GetGuid(), razorpay.ValueKind == JsonValueKind.Null ? null : razorpay.GetProperty("orderId").GetString());
    }

    private static async Task Run<THandler>(Shop shop) where THandler : IJobHandler
    {
        using var scope = shop.Api.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<THandler>().HandleAsync(new JobContext(Guid.NewGuid(), "{}", 1), default);
    }

    [Fact]
    public async Task Holds_past_15_minutes_are_released_and_younger_ones_are_kept()
    {
        await using var shop = await Shop.CreateAsync();
        var old = await StartAsync(shop, quantity: 2);
        shop.Api.Clock.Advance(TimeSpan.FromMinutes(10));
        var young = await StartAsync(shop, offset: 1);
        shop.Api.Clock.Advance(TimeSpan.FromMinutes(6));

        await Run<ReleaseExpiredReservationsHandler>(shop);

        Assert.Equal("expired", await shop.Scalar<string>("SELECT status FROM orders.checkout_sessions WHERE id = @s", ("s", old.Session)));
        Assert.Equal(0, await shop.Scalar<int>("SELECT reserved FROM inventory.stock WHERE variant_id = @v", ("v", old.Variant)));
        Assert.Equal("released", await shop.Scalar<string>("SELECT status FROM inventory.reservations WHERE checkout_session_id = @s", ("s", old.Session)));
        Assert.Equal("open", await shop.Scalar<string>("SELECT status FROM orders.checkout_sessions WHERE id = @s", ("s", young.Session)));
        Assert.Equal(1, await shop.Scalar<int>("SELECT reserved FROM inventory.stock WHERE variant_id = @v", ("v", young.Variant)));
    }

    [Fact]
    public async Task A_payment_captured_without_a_confirm_call_is_found_by_reconciliation_and_finalised()
    {
        await using var shop = await Shop.CreateAsync();
        var fake = shop.Api.Services.GetRequiredService<FakePaymentGateway>();
        var paid = await StartAsync(shop);
        fake.Pay(paid.RazorpayOrder!);
        var failed = await StartAsync(shop, offset: 1);
        fake.Pay(failed.RazorpayOrder!, succeed: false);
        shop.Api.Clock.Advance(TimeSpan.FromMinutes(5));
        var recent = await StartAsync(shop, offset: 2);
        fake.Pay(recent.RazorpayOrder!);
        shop.Api.Clock.Advance(TimeSpan.FromMinutes(6));

        await Run<ReconcilePaymentsHandler>(shop);

        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM platform.jobs WHERE type = 'FinalizeCheckout' AND dedupe_key = @k", ("k", SharedJobs.FinalizeDedupeKey(paid.Session))));
        Assert.Equal(0L, await shop.Scalar<long>("SELECT count(*) FROM platform.jobs WHERE type = 'FinalizeCheckout' AND dedupe_key = @k", ("k", SharedJobs.FinalizeDedupeKey(recent.Session))));
        Assert.Equal("failed", await shop.Scalar<string>("SELECT status FROM payments.payments WHERE checkout_session_id = @s", ("s", failed.Session)));
    }

    [Fact]
    public async Task Cod_orders_not_confirmed_within_24_hours_are_cancelled_and_restocked()
    {
        await using var shop = await Shop.CreateAsync();
        await shop.Exec("INSERT INTO platform.settings (key, value) VALUES ('cod', '{\"enabled\":true,\"maxOrderMinor\":500000,\"feeMinor\":0,\"maxRefusedDeliveries\":2,\"maxOrdersPerPhonePerDay\":5,\"confirmAboveMinor\":null,\"confirmFirstOrder\":true}')");
        var started = await StartAsync(shop, method: "cod", stock: 4, quantity: 2);
        var confirmed = await Read(await started.Browser.SendAsync(HttpMethod.Post, $"/api/v1/checkout/sessions/{started.Session}/confirm", new { },
            headers: new Dictionary<string, string> { ["Idempotency-Key"] = Guid.NewGuid().ToString() }));
        Assert.Equal("awaiting_confirmation", confirmed.GetProperty("status").GetString());
        Assert.Equal(2, await shop.Scalar<int>("SELECT on_hand FROM inventory.stock WHERE variant_id = @v", ("v", started.Variant)));

        shop.Api.Clock.Advance(TimeSpan.FromHours(23));
        await Run<CancelUnconfirmedCodHandler>(shop);
        Assert.Equal("awaiting_confirmation", await shop.Scalar<string>("SELECT status FROM orders.orders"));

        shop.Api.Clock.Advance(TimeSpan.FromHours(2));
        await Run<CancelUnconfirmedCodHandler>(shop);

        Assert.Equal("cancelled", await shop.Scalar<string>("SELECT status FROM orders.orders"));
        Assert.Equal(4, await shop.Scalar<int>("SELECT on_hand FROM inventory.stock WHERE variant_id = @v", ("v", started.Variant)));
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM orders.order_events WHERE to_status = 'cancelled' AND actor = 'system'"));
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM platform.outbox_messages WHERE type = 'OrderCancelled'"));
    }

    [Fact]
    public async Task Bags_past_their_expiry_are_deleted()
    {
        await using var shop = await Shop.CreateAsync();
        var guest = shop.Api.NewBrowser();
        await guest.PostAsync("/api/v1/cart/items", new { variantId = await shop.Variant() });
        shop.Api.Clock.Advance(TimeSpan.FromDays(20));
        var fresh = shop.Api.NewBrowser();
        await fresh.PostAsync("/api/v1/cart/items", new { variantId = await shop.Variant(1) });
        shop.Api.Clock.Advance(TimeSpan.FromDays(11));

        await Run<CleanupExpiredCartsHandler>(shop);

        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM cart.carts"));
        Assert.Single((await Read(await fresh.GetAsync("/api/v1/cart"))).GetProperty("lines").EnumerateArray());
    }
}
