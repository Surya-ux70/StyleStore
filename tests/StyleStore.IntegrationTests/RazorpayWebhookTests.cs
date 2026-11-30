using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Payments.Gateway;
using StyleStore.Persistence;

namespace StyleStore.IntegrationTests;

/// <summary>POST /api/v1/webhooks/razorpay and the Development-only POST /api/v1/dev/payments/pay (fake gateway).</summary>
[Collection(PostgresCollection.Name)]
public class RazorpayWebhookTests(PostgresFixture db)
{
    private const string Webhook = "/api/v1/webhooks/razorpay";

    private static async Task<HttpResponseMessage> Send(AuthApi api, string body, string? signature = null, string? eventId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Webhook) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Razorpay-Signature", signature ?? Signatures.Hmac(FakePaymentGateway.WebhookSecret, body));
        if (eventId is not null)
        {
            request.Headers.Add("X-Razorpay-Event-Id", eventId);
        }

        return await api.NewBrowserClient().SendAsync(request);
    }

    /// <summary>A payment row for a new checkout session, as checkout creates it.</summary>
    private async Task<(Guid Session, Guid Payment, string OrderId)> PaymentAsync(AuthApi api, long amount = 129_900)
    {
        var session = Guid.NewGuid();
        var orderId = "order_" + Guid.NewGuid().ToString("N")[..14];
        using var scope = api.Services.CreateScope();
        var record = await scope.ServiceProvider.GetRequiredService<IPaymentLedger>().CreateAsync(session, orderId, amount);
        return (session, record.Id, orderId);
    }

    private static string Captured(string orderId, string paymentId) =>
        Event("payment.captured", "payment", new { id = paymentId, order_id = orderId, status = "captured", amount = 129900, method = "upi" });

    private static string Event(string type, string kind, object entity) =>
        JsonSerializer.Serialize(new Dictionary<string, object> { ["event"] = type, ["payload"] = new Dictionary<string, object> { [kind] = new { entity } } });

    [Fact]
    public async Task A_bad_signature_is_refused_and_nothing_is_stored()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var eventId = "evt_" + Guid.NewGuid().ToString("N");

        var response = await Send(api, Captured("order_x", "pay_x"), signature: "deadbeef", eventId: eventId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0L, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.webhook_events WHERE event_id = @id", ("id", eventId)));
    }

    [Fact]
    public async Task A_captured_payment_queues_one_finalize_job_even_when_the_event_is_sent_twice()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (session, _, orderId) = await PaymentAsync(api);
        var eventId = "evt_" + Guid.NewGuid().ToString("N");
        var body = Captured(orderId, "pay_" + Guid.NewGuid().ToString("N")[..12]);

        var first = await Send(api, body, eventId: eventId);
        var second = await Send(api, body, eventId: eventId);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Contains("duplicate", await second.Content.ReadAsStringAsync());
        Assert.Equal(1L, await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM platform.jobs WHERE type = 'FinalizeCheckout' AND dedupe_key = @key", ("key", SharedJobs.FinalizeDedupeKey(session))));
        Assert.True(await TestDb.ScalarAsync<bool>(db.ConnectionString,
            "SELECT processed_at IS NOT NULL FROM platform.webhook_events WHERE provider = 'razorpay' AND event_id = @id", ("id", eventId)));
    }

    [Fact]
    public async Task A_failed_payment_marks_the_payment_failed()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (_, payment, orderId) = await PaymentAsync(api);
        var body = Event("payment.failed", "payment", new { id = "pay_f" + Guid.NewGuid().ToString("N"), order_id = orderId, status = "failed", amount = 129900 });

        Assert.Equal(HttpStatusCode.OK, (await Send(api, body, eventId: "evt_" + Guid.NewGuid().ToString("N"))).StatusCode);

        Assert.Equal("failed", await TestDb.ScalarAsync<string>(db.ConnectionString, "SELECT status FROM payments.payments WHERE id = @id", ("id", payment)));
    }

    [Fact]
    public async Task A_processed_refund_is_recorded_and_the_payment_shows_refunded()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (_, payment, _) = await PaymentAsync(api, amount: 50_000);
        var providerPayment = "pay_r" + Guid.NewGuid().ToString("N")[..12];
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE payments.payments SET status = 'captured', provider_payment_id = @p WHERE id = @id", ("p", providerPayment), ("id", payment));
        var refundId = "rfnd_" + Guid.NewGuid().ToString("N")[..12];
        var body = Event("refund.processed", "refund", new { id = refundId, payment_id = providerPayment, amount = 50000, status = "processed" });

        Assert.Equal(HttpStatusCode.OK, (await Send(api, body, eventId: "evt_" + Guid.NewGuid().ToString("N"))).StatusCode);

        Assert.Equal("refunded", await TestDb.ScalarAsync<string>(db.ConnectionString, "SELECT status FROM payments.payments WHERE id = @id", ("id", payment)));
        Assert.Equal("processed", await TestDb.ScalarAsync<string>(db.ConnectionString, "SELECT status FROM payments.refunds WHERE provider_refund_id = @r", ("r", refundId)));
    }

    [Fact]
    public async Task Events_for_unknown_orders_and_unknown_types_are_acknowledged_without_effect()
    {
        await using var api = new AuthApi(db.ConnectionString);

        Assert.Equal(HttpStatusCode.OK, (await Send(api, Captured("order_nobody", "pay_nobody"), eventId: "evt_" + Guid.NewGuid().ToString("N"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(api, """{"event":"settlement.processed","payload":{}}""")).StatusCode);
    }

    [Fact]
    public async Task The_fake_pay_endpoint_returns_a_signature_the_gateway_accepts()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var fake = api.Services.GetRequiredService<FakePaymentGateway>();
        var order = await fake.CreateOrderAsync(10_000, Guid.NewGuid().ToString());
        var browser = api.NewBrowser();

        var paid = await Browser.ReadAsync(await browser.PostAsync("/api/v1/dev/payments/pay", new { orderId = order.OrderId }));
        var missing = await browser.PostAsync("/api/v1/dev/payments/pay", new { orderId = "order_nope" });

        Assert.True(fake.VerifyPaymentSignature(order.OrderId, paid.GetProperty("razorpayPaymentId").GetString()!, paid.GetProperty("razorpaySignature").GetString()!));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
