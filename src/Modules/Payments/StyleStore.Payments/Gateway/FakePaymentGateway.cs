using System.Text.Json;
using StyleStore.Persistence;

namespace StyleStore.Payments.Gateway;

/// <summary>
/// Stands in for Razorpay in Development and tests: signatures use fixed secrets and <see cref="Pay"/> plays the shopper
/// paying in the widget. Nothing leaves the machine. Tests keep the orders and payments in memory; in Development they live
/// in a small JSON file (<paramref name="stateFile"/>) so the API and the worker see the same payments, as they would at
/// Razorpay (the webhook and reconciliation run in the worker).
/// </summary>
public sealed class FakePaymentGateway(string? stateFile = null) : IPaymentGateway
{
    public const string FakeKeyId = "rzp_test_fake";
    public const string KeySecret = "fake_key_secret";
    public const string WebhookSecret = "fake_webhook_secret";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Lock _gate = new();
    private State _memory = new();

    public string KeyId => FakeKeyId;

    /// <summary>Makes the next calls throw, to test what happens when Razorpay is down.</summary>
    public bool Down { get; set; }

    public IReadOnlyDictionary<string, long> Refunds => Read(s => new Dictionary<string, long>(s.Refunds));

    public Task<GatewayOrder> CreateOrderAsync(long amountMinor, string receipt, CancellationToken cancellationToken = default)
    {
        ThrowIfDown();
        return Task.FromResult(Change(s =>
        {
            // Like Razorpay with a receipt, the same receipt is not turned into a second order here.
            var existing = s.Orders.Values.FirstOrDefault(o => o.OrderId.EndsWith(receipt, StringComparison.Ordinal) && o.AmountMinor == amountMinor);
            if (existing is not null)
            {
                return existing;
            }

            var order = new GatewayOrder($"order_fake{Guid.NewGuid():N}"[..20] + "_" + receipt, amountMinor);
            s.Orders[order.OrderId] = order;
            return order;
        }));
    }

    public bool VerifyPaymentSignature(string orderId, string paymentId, string signature) =>
        Signatures.Matches(KeySecret, Signatures.PaymentMessage(orderId, paymentId), signature);

    public bool VerifyWebhookSignature(string body, string signature) => Signatures.Matches(WebhookSecret, body, signature);

    public Task<GatewayPayment?> GetPaymentAsync(string paymentId, CancellationToken cancellationToken = default)
    {
        ThrowIfDown();
        return Task.FromResult(Read(s => s.Payments.TryGetValue(paymentId, out var payment) ? payment : null));
    }

    public Task<IReadOnlyList<GatewayPayment>> GetOrderPaymentsAsync(string orderId, CancellationToken cancellationToken = default)
    {
        ThrowIfDown();
        return Task.FromResult<IReadOnlyList<GatewayPayment>>(Read(s => s.Payments.Values.Where(p => p.OrderId == orderId).ToList()));
    }

    public Task<string> RefundAsync(string paymentId, long amountMinor, string receipt, CancellationToken cancellationToken = default)
    {
        ThrowIfDown();
        return Task.FromResult(Change(s =>
        {
            if (!s.Payments.TryGetValue(paymentId, out var payment) || payment.Status != "captured")
            {
                throw new PaymentGatewayException($"Fake gateway: payment {paymentId} cannot be refunded.");
            }

            var id = $"rfnd_fake_{receipt}";
            s.Refunds.TryAdd(id, amountMinor);
            return id;
        }));
    }

    /// <summary>
    /// Plays the shopper paying for <paramref name="orderId"/> in the widget. Returns what the widget hands the browser:
    /// payment id and signature. A failed payment returns no signature.
    /// </summary>
    public (string PaymentId, string? Signature) Pay(string orderId, bool succeed = true, string method = "upi", long? amountMinor = null) => Change(s =>
    {
        if (!s.Orders.TryGetValue(orderId, out var order))
        {
            throw new InvalidOperationException($"Fake gateway: no order {orderId}.");
        }

        var paymentId = $"pay_fake{Guid.NewGuid():N}"[..22];
        s.Payments[paymentId] = new GatewayPayment(paymentId, orderId, succeed ? "captured" : "failed", amountMinor ?? order.AmountMinor, method);
        return (paymentId, succeed ? Signatures.Hmac(KeySecret, Signatures.PaymentMessage(orderId, paymentId)) : (string?)null);
    });

    private void ThrowIfDown()
    {
        if (Down)
        {
            throw new PaymentGatewayException("Fake gateway is down.");
        }
    }

    private T Read<T>(Func<State, T> read)
    {
        lock (_gate)
        {
            return read(Load());
        }
    }

    private T Change<T>(Func<State, T> change)
    {
        lock (_gate)
        {
            if (stateFile is null)
            {
                return change(_memory);
            }

            // One process at a time: the file is opened exclusively for the whole read-change-write.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    using var stream = new FileStream(stateFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    var state = stream.Length == 0 ? new State() : JsonSerializer.Deserialize<State>(stream, Json) ?? new State();
                    var result = change(state);
                    stream.SetLength(0);
                    JsonSerializer.Serialize(stream, state, Json);
                    return result;
                }
                catch (IOException) when (attempt < 50)
                {
                    Thread.Sleep(20);
                }
            }
        }
    }

    private State Load()
    {
        if (stateFile is null)
        {
            return _memory;
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(stateFile))
                {
                    return new State();
                }

                using var stream = new FileStream(stateFile, FileMode.Open, FileAccess.Read, FileShare.Read);
                return stream.Length == 0 ? new State() : JsonSerializer.Deserialize<State>(stream, Json) ?? new State();
            }
            catch (IOException) when (attempt < 50)
            {
                Thread.Sleep(20);
            }
        }
    }

    private sealed class State
    {
        public Dictionary<string, GatewayOrder> Orders { get; set; } = [];

        public Dictionary<string, GatewayPayment> Payments { get; set; } = [];

        public Dictionary<string, long> Refunds { get; set; } = [];
    }
}
