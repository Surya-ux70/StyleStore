using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Notifications;
using StyleStore.Payments.Gateway;
using StyleStore.Persistence;
using StyleStore.SharedKernel.Sms;

namespace StyleStore.IntegrationTests;

/// <summary>
/// Order messages (OrderPlaced, OrderCancelled, CheckoutRefunded → SendSms job and SendEmail), the SendSms job itself,
/// GET /api/v1/account/orders/{number} and POST /api/v1/account/orders/{number}/confirm.
/// </summary>
public class OrderMessagesTests
{
    private static Task<JsonElement> Read(HttpResponseMessage response) => Shop.Read(response);

    private static Dictionary<string, string> Key() => new() { ["Idempotency-Key"] = Guid.NewGuid().ToString() };

    /// <summary>Places an order for one ₹1,299 item and returns the browser and the order number.</summary>
    private static async Task<(Browser Browser, string Number, Guid Customer)> PlaceAsync(Shop shop, string method = "prepaid", string? email = "asha@example.com")
    {
        var browser = shop.Api.NewBrowser();
        var customer = (await browser.SignInAsync(Shop.NewPhone())).GetProperty("id").GetGuid();
        if (email is not null)
        {
            await browser.PatchAsync("/api/v1/me", new { email, name = "Asha" });
        }

        var variant = await shop.Variant();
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
        await browser.PostAsync("/api/v1/cart/items", new { variantId = variant });
        var session = await Read(await browser.SendAsync(HttpMethod.Post, "/api/v1/checkout/sessions", new { addressId = address, paymentMethod = method }, headers: Key()));
        object confirm = new { };
        if (method == "prepaid")
        {
            var orderId = session.GetProperty("razorpay").GetProperty("orderId").GetString()!;
            var (paymentId, signature) = shop.Api.Services.GetRequiredService<FakePaymentGateway>().Pay(orderId);
            confirm = new { razorpayOrderId = orderId, razorpayPaymentId = paymentId, razorpaySignature = signature };
        }

        var placed = await Read(await browser.SendAsync(HttpMethod.Post, $"/api/v1/checkout/sessions/{session.GetProperty("sessionId").GetGuid()}/confirm", confirm, headers: Key()));
        return (browser, placed.GetProperty("orderNumber").GetString()!, customer);
    }

    /// <summary>Delivers the newest outbox event of <paramref name="type"/> to its handler, as the worker would.</summary>
    private static async Task Deliver(Shop shop, string type)
    {
        var (id, payload) = (await TestDb.QueryAsync(shop.ConnectionString,
            "SELECT id, payload::text FROM platform.outbox_messages WHERE type = @t ORDER BY occurred_at DESC LIMIT 1", r => (r.GetGuid(0), r.GetString(1)), ("t", type))).Single();
        using var scope = shop.Api.Services.CreateScope();
        var handler = scope.ServiceProvider.GetServices<IOutboxHandler>().Single(h => h.EventType == type);
        await handler.HandleAsync(id, payload, default);
    }

    private static Task<List<(string Template, string Payload)>> SmsJobs(Shop shop) => TestDb.QueryAsync(shop.ConnectionString,
        "SELECT payload ->> 'template', payload::text FROM platform.jobs WHERE type = 'SendSms' ORDER BY run_after", r => (r.GetString(0), r.GetString(1)));

    private static Task<List<(string Subject, string Text)>> Emails(Shop shop) => TestDb.QueryAsync(shop.ConnectionString,
        "SELECT payload ->> 'subject', payload ->> 'text' FROM platform.outbox_messages WHERE type = 'SendEmail' ORDER BY occurred_at", r => (r.GetString(0), r.GetString(1)));

    [Fact]
    public async Task A_placed_order_queues_an_sms_and_an_email_with_the_number_items_and_total()
    {
        await using var shop = await Shop.CreateAsync();
        var (_, number, _) = await PlaceAsync(shop);

        await Deliver(shop, "OrderPlaced");

        var (template, payload) = Assert.Single(await SmsJobs(shop));
        Assert.Equal("OrderPlaced", template);
        Assert.Contains(number, payload);
        Assert.Contains("₹1,299", JsonDocument.Parse(payload).RootElement.GetProperty("variables").GetProperty("AMOUNT").GetString());
        var (subject, text) = Assert.Single(await Emails(shop));
        Assert.Equal($"Order {number} confirmed", subject);
        Assert.Contains("Hello Asha", text);
        Assert.Contains("Total: ₹1,299", text);
        Assert.Contains("Paid online.", text);
        Assert.Contains($"/account/orders/{number}", text);

        // Delivered twice (the outbox may repeat): still one SMS job while it waits.
        await Deliver(shop, "OrderPlaced");
        Assert.Single(await SmsJobs(shop));
    }

    [Fact]
    public async Task Without_an_email_only_the_sms_goes_and_the_sms_job_sends_through_the_configured_sender()
    {
        await using var shop = await Shop.CreateAsync();
        await PlaceAsync(shop, email: null);
        await Deliver(shop, "OrderPlaced");
        Assert.Empty(await Emails(shop));

        var payload = (await SmsJobs(shop)).Single().Payload;
        using (var scope = shop.Api.Services.CreateScope())
        {
            await ActivatorUtilities.CreateInstance<SendSmsHandler>(scope.ServiceProvider).HandleAsync(new JobContext(Guid.NewGuid(), payload, 1), default);
        }

        var sent = shop.Api.Sms.Sent[^1];
        Assert.Equal(SmsTemplate.OrderPlaced, sent.Template);
        Assert.StartsWith("SS-", sent.Variables["NUMBER"]);
    }

    [Fact]
    public async Task A_held_cod_order_asks_for_confirmation_and_the_customer_confirms_it_once()
    {
        await using var shop = await Shop.CreateAsync();
        await shop.Exec("INSERT INTO platform.settings (key, value) VALUES ('cod', '{\"enabled\":true,\"maxOrderMinor\":500000,\"feeMinor\":0,\"maxRefusedDeliveries\":2,\"maxOrdersPerPhonePerDay\":5,\"confirmAboveMinor\":null,\"confirmFirstOrder\":true}')");
        var (browser, number, _) = await PlaceAsync(shop, method: "cod");

        await Deliver(shop, "OrderPlaced");
        Assert.Equal("OrderNeedsConfirmation", (await SmsJobs(shop)).Single().Template);
        Assert.Equal($"Please confirm your order {number}", (await Emails(shop)).Single().Subject);

        var confirmed = await Read(await browser.PostAsync($"/api/v1/account/orders/{number}/confirm"));
        var again = await Read(await browser.PostAsync($"/api/v1/account/orders/{number.ToLowerInvariant()}/confirm"));

        Assert.Equal("confirmed", confirmed.GetProperty("status").GetString());
        Assert.Equal("confirmed", again.GetProperty("status").GetString());
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM orders.order_events WHERE from_status = 'awaiting_confirmation' AND to_status = 'confirmed' AND actor = 'customer'"));
    }

    [Fact]
    public async Task The_order_detail_shows_lines_totals_address_and_timeline_to_its_customer_only()
    {
        await using var shop = await Shop.CreateAsync();
        var (browser, number, _) = await PlaceAsync(shop);
        var stranger = await shop.SignedInAsync();

        var response = await browser.GetAsync($"/api/v1/account/orders/{number}");
        var order = await Read(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(number, order.GetProperty("number").GetString());
        Assert.Equal("confirmed", order.GetProperty("status").GetString());
        Assert.Equal(129_900, order.GetProperty("totals").GetProperty("totalMinor").GetInt64());
        var line = order.GetProperty("items")[0];
        Assert.Equal(1, line.GetProperty("quantity").GetInt32());
        Assert.False(string.IsNullOrEmpty(line.GetProperty("slug").GetString()));
        Assert.Equal("560038", order.GetProperty("address").GetProperty("pincode").GetString());
        Assert.Equal("confirmed", order.GetProperty("timeline")[0].GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/account/orders/{number}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync($"/api/v1/account/orders/{number}/confirm")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await shop.Api.NewBrowser().GetAsync($"/api/v1/account/orders/{number}")).StatusCode);
    }

    [Fact]
    public async Task Cancellations_and_refunds_send_their_own_messages()
    {
        await using var shop = await Shop.CreateAsync();
        var (_, number, customer) = await PlaceAsync(shop);
        var orderId = await shop.Scalar<Guid>("SELECT id FROM orders.orders WHERE number = @n", ("n", number));
        await shop.Exec("INSERT INTO platform.outbox_messages (id, type, payload, occurred_at) VALUES (gen_random_uuid(), 'OrderCancelled', @p::jsonb, now())",
            ("p", JsonSerializer.Serialize(new { orderId, reason = "unconfirmed_cod" })));
        await shop.Exec("INSERT INTO platform.outbox_messages (id, type, payload, occurred_at) VALUES (gen_random_uuid(), 'CheckoutRefunded', @p::jsonb, now())",
            ("p", JsonSerializer.Serialize(new { sessionId = Guid.NewGuid(), customerId = customer, amountMinor = 129_900 })));

        await Deliver(shop, "OrderCancelled");
        await Deliver(shop, "CheckoutRefunded");

        var templates = (await SmsJobs(shop)).Select(j => j.Template).ToList();
        Assert.Contains("OrderCancelled", templates);
        Assert.Contains("PaymentRefunded", templates);
        var subjects = (await Emails(shop)).Select(e => e.Subject).ToList();
        Assert.Contains($"Order {number} cancelled", subjects);
        Assert.Contains("Sorry, we couldn't place your order", subjects);
    }
}
