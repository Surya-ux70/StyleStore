using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using StyleStore.Persistence;

namespace StyleStore.Payments.Gateway;

/// <summary>
/// Razorpay's REST API (orders, payments, refunds) with key-id / key-secret basic authentication. Payments are captured
/// automatically (set "auto-capture" in the Razorpay dashboard); amounts are in paise and the currency is always INR.
/// </summary>
public sealed class RazorpayGateway : IPaymentGateway
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly HttpClient _http;
    private readonly RazorpayOptions _options;

    public RazorpayGateway(HttpClient http, IOptions<RazorpayOptions> options)
    {
        _http = http;
        _options = options.Value;
        _http.BaseAddress ??= new Uri(_options.BaseUrl.EndsWith('/') ? _options.BaseUrl : _options.BaseUrl + "/");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.KeyId}:{_options.KeySecret}")));
    }

    public string KeyId => _options.KeyId ?? "";

    public async Task<GatewayOrder> CreateOrderAsync(long amountMinor, string receipt, CancellationToken cancellationToken = default)
    {
        var order = await SendAsync<OrderDto>(HttpMethod.Post, "orders", new { amount = amountMinor, currency = "INR", receipt, payment_capture = 1 }, cancellationToken);
        return new GatewayOrder(order!.Id, order.Amount);
    }

    public bool VerifyPaymentSignature(string orderId, string paymentId, string signature) =>
        Signatures.Matches(_options.KeySecret ?? "", Signatures.PaymentMessage(orderId, paymentId), signature);

    public bool VerifyWebhookSignature(string body, string signature) => Signatures.Matches(_options.WebhookSecret ?? "", body, signature);

    public async Task<GatewayPayment?> GetPaymentAsync(string paymentId, CancellationToken cancellationToken = default)
    {
        var payment = await SendAsync<PaymentDto>(HttpMethod.Get, $"payments/{Uri.EscapeDataString(paymentId)}", null, cancellationToken, allowNotFound: true);
        return payment?.ToGateway();
    }

    public async Task<IReadOnlyList<GatewayPayment>> GetOrderPaymentsAsync(string orderId, CancellationToken cancellationToken = default)
    {
        var list = await SendAsync<PaymentList>(HttpMethod.Get, $"orders/{Uri.EscapeDataString(orderId)}/payments", null, cancellationToken, allowNotFound: true);
        return list?.Items.Select(p => p.ToGateway()).ToList() ?? [];
    }

    public async Task<string> RefundAsync(string paymentId, long amountMinor, string receipt, CancellationToken cancellationToken = default)
    {
        var refund = await SendAsync<RefundDto>(HttpMethod.Post, $"payments/{Uri.EscapeDataString(paymentId)}/refund", new { amount = amountMinor, receipt, speed = "normal" }, cancellationToken);
        return refund!.Id;
    }

    private async Task<T?> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken, bool allowNotFound = false)
        where T : class
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new PaymentGatewayException($"Razorpay {method} {path} failed: {ex.Message}", ex);
        }

        using (response)
        {
            if (allowNotFound && (int)response.StatusCode is 400 or 404)
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                // Razorpay's error body describes the problem; it never contains the key secret.
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new PaymentGatewayException($"Razorpay {method} {path} answered {(int)response.StatusCode}: {text[..Math.Min(text.Length, 300)]}");
            }

            return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken);
        }
    }

    private sealed record OrderDto(string Id, long Amount);

    private sealed record RefundDto(string Id);

    private sealed record PaymentList(List<PaymentDto> Items);

    private sealed record PaymentDto(string Id, [property: JsonPropertyName("order_id")] string? OrderId, string Status, long Amount, string? Method)
    {
        public GatewayPayment ToGateway() => new(Id, OrderId ?? "", Status, Amount, Method);
    }
}
