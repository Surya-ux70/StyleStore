using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;
using StyleStore.Payments.Gateway;
using StyleStore.Persistence;

namespace StyleStore.UnitTests;

public class PaymentGatewayTests
{
    private sealed class Stub(Func<HttpRequestMessage, string?, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string? Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add((request, body));
            return answer(request, body);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static RazorpayGateway Gateway(Stub stub) => new(
        new HttpClient(stub),
        Options.Create(new RazorpayOptions { KeyId = "rzp_test_key", KeySecret = "secret", WebhookSecret = "hook", BaseUrl = "https://razorpay.test/v1" }));

    [Fact]
    public void Signatures_are_lower_case_hex_hmac_sha256_and_compared_safely()
    {
        // Known value: HMAC-SHA256("secret", "order_1|pay_1").
        var expected = Signatures.Hmac("secret", "order_1|pay_1");

        Assert.Equal(64, expected.Length);
        Assert.True(Signatures.Matches("secret", Signatures.PaymentMessage("order_1", "pay_1"), expected.ToUpperInvariant()));
        Assert.False(Signatures.Matches("secret", "order_1|pay_2", expected));
        Assert.False(Signatures.Matches("secret", "order_1|pay_1", null));
        Assert.False(Signatures.Matches("", "order_1|pay_1", expected));
    }

    [Fact]
    public async Task Creating_an_order_sends_paise_in_INR_with_our_receipt_and_basic_auth()
    {
        var stub = new Stub((_, _) => Json("""{"id":"order_ABC","amount":129900,"currency":"INR","status":"created"}"""));

        var order = await Gateway(stub).CreateOrderAsync(129_900, "session-1");

        Assert.Equal(new GatewayOrder("order_ABC", 129_900), order);
        var (request, body) = Assert.Single(stub.Calls);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://razorpay.test/v1/orders", request.RequestUri!.ToString());
        Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
        Assert.Equal("rzp_test_key:secret", Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization.Parameter!)));
        using var json = JsonDocument.Parse(body!);
        Assert.Equal(129_900, json.RootElement.GetProperty("amount").GetInt64());
        Assert.Equal("INR", json.RootElement.GetProperty("currency").GetString());
        Assert.Equal("session-1", json.RootElement.GetProperty("receipt").GetString());
    }

    [Fact]
    public async Task Payments_are_read_with_their_order_status_and_method_and_missing_ones_are_null()
    {
        var stub = new Stub((request, _) => request.RequestUri!.AbsolutePath.EndsWith("pay_missing", StringComparison.Ordinal)
            ? Json("""{"error":{"code":"BAD_REQUEST_ERROR"}}""", HttpStatusCode.BadRequest)
            : request.RequestUri.AbsolutePath.EndsWith("/payments", StringComparison.Ordinal)
                ? Json("""{"items":[{"id":"pay_1","order_id":"order_1","status":"failed","amount":100,"method":"card"},{"id":"pay_2","order_id":"order_1","status":"captured","amount":100,"method":"upi"}]}""")
                : Json("""{"id":"pay_2","order_id":"order_1","status":"captured","amount":100,"method":"upi"}"""));
        var gateway = Gateway(stub);

        Assert.Equal(new GatewayPayment("pay_2", "order_1", "captured", 100, "upi"), await gateway.GetPaymentAsync("pay_2"));
        Assert.Null(await gateway.GetPaymentAsync("pay_missing"));
        Assert.Equal(["failed", "captured"], (await gateway.GetOrderPaymentsAsync("order_1")).Select(p => p.Status));
    }

    [Fact]
    public async Task Provider_errors_and_outages_become_gateway_exceptions()
    {
        var failing = Gateway(new Stub((_, _) => Json("""{"error":{"description":"Authentication failed"}}""", HttpStatusCode.Unauthorized)));
        var down = Gateway(new Stub((_, _) => throw new HttpRequestException("no route")));

        var refused = await Assert.ThrowsAsync<PaymentGatewayException>(() => failing.CreateOrderAsync(100, "r"));
        Assert.Contains("401", refused.Message);
        Assert.DoesNotContain("secret", refused.Message);
        await Assert.ThrowsAsync<PaymentGatewayException>(() => down.RefundAsync("pay_1", 100, "r"));
    }

    [Fact]
    public void The_webhook_signature_uses_the_webhook_secret_over_the_raw_body()
    {
        var gateway = Gateway(new Stub((_, _) => Json("{}")));
        const string body = """{"event":"payment.captured"}""";

        Assert.True(gateway.VerifyWebhookSignature(body, Signatures.Hmac("hook", body)));
        Assert.False(gateway.VerifyWebhookSignature(body, Signatures.Hmac("secret", body)));
        Assert.True(gateway.VerifyPaymentSignature("order_1", "pay_1", Signatures.Hmac("secret", "order_1|pay_1")));
    }

    [Fact]
    public async Task The_fake_plays_a_payment_with_a_valid_signature_and_refunds_only_captured_payments()
    {
        var fake = new FakePaymentGateway();
        var order = await fake.CreateOrderAsync(5_000, "s1");
        var again = await fake.CreateOrderAsync(5_000, "s1");

        var (paid, signature) = fake.Pay(order.OrderId);
        var (failed, none) = fake.Pay(order.OrderId, succeed: false);

        Assert.Equal(order, again);
        Assert.True(fake.VerifyPaymentSignature(order.OrderId, paid, signature!));
        Assert.Null(none);
        Assert.Equal("captured", (await fake.GetPaymentAsync(paid))!.Status);
        Assert.Equal(2, (await fake.GetOrderPaymentsAsync(order.OrderId)).Count);
        Assert.StartsWith("rfnd_fake_", await fake.RefundAsync(paid, 5_000, "x"));
        await Assert.ThrowsAsync<PaymentGatewayException>(() => fake.RefundAsync(failed, 5_000, "y"));
    }

    [Fact]
    public async Task Two_fakes_sharing_a_state_file_see_each_others_orders_and_payments_like_the_api_and_worker_do()
    {
        var file = Path.Combine(Path.GetTempPath(), $"fake-razorpay-{Guid.NewGuid():N}.json");
        try
        {
            var api = new FakePaymentGateway(file);
            var worker = new FakePaymentGateway(file);
            var order = await api.CreateOrderAsync(12_345, "s9");
            var (paymentId, _) = api.Pay(order.OrderId);

            Assert.Equal("captured", (await worker.GetPaymentAsync(paymentId))!.Status);
            Assert.Single(await worker.GetOrderPaymentsAsync(order.OrderId));
            await worker.RefundAsync(paymentId, 12_345, "s9");
            Assert.Single(api.Refunds);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("Development", null, true)]
    [InlineData("Production", null, false)]
    [InlineData("Production", "rzp_live_x", true)]
    public void The_fake_is_refused_outside_development_and_real_keys_need_all_three_values(string environment, string? keyId, bool ok)
    {
        var validator = new RazorpayOptionsValidator(new HostingEnvironment { EnvironmentName = environment });
        var options = new RazorpayOptions { KeyId = keyId, KeySecret = keyId is null ? null : "s", WebhookSecret = keyId is null ? null : "w" };

        Assert.Equal(ok, validator.Validate(null, options).Succeeded);
        Assert.False(validator.Validate(null, new RazorpayOptions { KeyId = "rzp_live_x" }).Succeeded);
    }
}
