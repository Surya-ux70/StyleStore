using System.Collections.Concurrent;
using StyleStore.Persistence;

namespace StyleStore.Payments.Gateway;

/// <summary>
/// Stands in for Razorpay in Development and tests: orders and payments live in memory, signatures use fixed secrets, and
/// <see cref="Pay"/> plays the shopper paying in the widget. Nothing leaves the machine.
/// </summary>
public sealed class FakePaymentGateway : IPaymentGateway
{
    public const string FakeKeyId = "rzp_test_fake";
    public const string KeySecret = "fake_key_secret";
    public const string WebhookSecret = "fake_webhook_secret";

    private readonly ConcurrentDictionary<string, GatewayOrder> _orders = new();
    private readonly ConcurrentDictionary<string, GatewayPayment> _payments = new();
    private readonly ConcurrentDictionary<string, long> _refunds = new();
    private int _counter;

    public string KeyId => FakeKeyId;

    /// <summary>Makes the next calls throw, to test what happens when Razorpay is down.</summary>
    public bool Down { get; set; }

    public IReadOnlyDictionary<string, long> Refunds => _refunds;

    public Task<GatewayOrder> CreateOrderAsync(long amountMinor, string receipt, CancellationToken cancellationToken = default)
    {
        ThrowIfDown();
        // Like Razorpay with a receipt, the same receipt is not turned into a second order here.
        var existing = _orders.Values.FirstOrDefault(o => o.OrderId.EndsWith(receipt, StringComparison.Ordinal) && o.AmountMinor == amountMinor);
        if (existing is not null)
        {
            return Task.FromResult(existing);
        }

        var order = new GatewayOrder($"order_fake{Interlocked.Increment(ref _counter):D6}_{receipt}", amountMinor);
        _orders[order.OrderId] = order;
        return Task.FromResult(order);
    }

    public bool VerifyPaymentSignature(string orderId, string paymentId, string signature) =>
        Signatures.Matches(KeySecret, Signatures.PaymentMessage(orderId, paymentId), signature);

    public bool VerifyWebhookSignature(string body, string signature) => Signatures.Matches(WebhookSecret, body, signature);

    public Task<GatewayPayment?> GetPaymentAsync(string paymentId, CancellationToken cancellationToken = default)
    {
        ThrowIfDown();
        return Task.FromResult(_payments.TryGetValue(paymentId, out var payment) ? payment : null);
    }

    public Task<IReadOnlyList<GatewayPayment>> GetOrderPaymentsAsync(string orderId, CancellationToken cancellationToken = default)
    {
        ThrowIfDown();
        return Task.FromResult<IReadOnlyList<GatewayPayment>>(_payments.Values.Where(p => p.OrderId == orderId).ToList());
    }

    public Task<string> RefundAsync(string paymentId, long amountMinor, string receipt, CancellationToken cancellationToken = default)
    {
        ThrowIfDown();
        if (!_payments.TryGetValue(paymentId, out var payment) || payment.Status != "captured")
        {
            throw new PaymentGatewayException($"Fake gateway: payment {paymentId} cannot be refunded.");
        }

        var id = $"rfnd_fake_{receipt}";
        _refunds.TryAdd(id, amountMinor);
        return Task.FromResult(id);
    }

    /// <summary>
    /// Plays the shopper paying for <paramref name="orderId"/> in the widget. Returns what the widget hands the browser:
    /// payment id and signature. A failed payment returns no signature.
    /// </summary>
    public (string PaymentId, string? Signature) Pay(string orderId, bool succeed = true, string method = "upi", long? amountMinor = null)
    {
        if (!_orders.TryGetValue(orderId, out var order))
        {
            throw new InvalidOperationException($"Fake gateway: no order {orderId}.");
        }

        var paymentId = $"pay_fake{Interlocked.Increment(ref _counter):D6}";
        _payments[paymentId] = new GatewayPayment(paymentId, orderId, succeed ? "captured" : "failed", amountMinor ?? order.AmountMinor, method);
        return (paymentId, succeed ? Signatures.Hmac(KeySecret, Signatures.PaymentMessage(orderId, paymentId)) : null);
    }

    private void ThrowIfDown()
    {
        if (Down)
        {
            throw new PaymentGatewayException("Fake gateway is down.");
        }
    }
}
