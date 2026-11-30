namespace StyleStore.Persistence;

/// <summary>An order at the payment provider (a Razorpay order), created before the shopper pays.</summary>
public sealed record GatewayOrder(string OrderId, long AmountMinor);

/// <summary>A payment as the provider reports it. <see cref="Status"/>: created, authorized, captured, refunded or failed.</summary>
public sealed record GatewayPayment(string PaymentId, string OrderId, string Status, long AmountMinor, string? Method);

/// <summary>The provider could not be reached or refused the request; the caller retries or tells the shopper.</summary>
public sealed class PaymentGatewayException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The payment provider (LLD section 5: IPaymentGateway, RazorpayGateway). Amounts are always in paise and always come from
/// our own checkout session, never from the browser.
/// </summary>
public interface IPaymentGateway
{
    /// <summary>The public key the browser's checkout widget needs.</summary>
    string KeyId { get; }

    /// <param name="receipt">Our reference (the checkout session id), so a retried call does not make a second order.</param>
    Task<GatewayOrder> CreateOrderAsync(long amountMinor, string receipt, CancellationToken cancellationToken = default);

    /// <summary>Checks the signature the checkout widget returns: HMAC-SHA256 of "order_id|payment_id" with the key secret.</summary>
    bool VerifyPaymentSignature(string orderId, string paymentId, string signature);

    /// <summary>Checks X-Razorpay-Signature: HMAC-SHA256 of the raw request body with the webhook secret.</summary>
    bool VerifyWebhookSignature(string body, string signature);

    Task<GatewayPayment?> GetPaymentAsync(string paymentId, CancellationToken cancellationToken = default);

    /// <summary>Every payment attempt on an order (used to reconcile when the browser never came back).</summary>
    Task<IReadOnlyList<GatewayPayment>> GetOrderPaymentsAsync(string orderId, CancellationToken cancellationToken = default);

    /// <returns>The provider's refund id.</returns>
    Task<string> RefundAsync(string paymentId, long amountMinor, string receipt, CancellationToken cancellationToken = default);
}

/// <summary>Our record of a payment (payments.payments).</summary>
public sealed record PaymentRecord(Guid Id, Guid CheckoutSessionId, Guid? OrderId, string? ProviderOrderId, string? ProviderPaymentId, long AmountMinor, string Status);

/// <summary>
/// payments.payments and payments.refunds for other modules (owned by the Payments module). Every write joins the caller's
/// transaction, so a payment is marked captured in the same transaction that creates its order.
/// </summary>
public interface IPaymentLedger
{
    Task<PaymentRecord> CreateAsync(Guid checkoutSessionId, string providerOrderId, long amountMinor, CancellationToken cancellationToken = default);

    Task<PaymentRecord?> FindBySessionAsync(Guid checkoutSessionId, CancellationToken cancellationToken = default);

    Task<PaymentRecord?> FindByProviderOrderAsync(string providerOrderId, CancellationToken cancellationToken = default);

    /// <summary>Marks the payment captured and links it to the order. Does nothing when it already is.</summary>
    Task MarkCapturedAsync(Guid paymentId, string providerPaymentId, string? method, Guid? orderId, CancellationToken cancellationToken = default);

    /// <summary>Marks a payment failed unless it was already captured or refunded.</summary>
    Task MarkFailedAsync(Guid paymentId, string? providerPaymentId, CancellationToken cancellationToken = default);

    /// <summary>Records a refund and marks the payment refunded (or partially refunded).</summary>
    Task RecordRefundAsync(Guid paymentId, long amountMinor, string providerRefundId, string status, CancellationToken cancellationToken = default);

    /// <summary>Open payments created before <paramref name="createdBefore"/> (status created), for reconciliation.</summary>
    Task<IReadOnlyList<PaymentRecord>> PendingAsync(DateTimeOffset createdBefore, int limit, CancellationToken cancellationToken = default);
}

/// <summary>
/// Incoming webhook events, stored once each (platform.webhook_events, LLD section 8). Providers resend events, so the
/// first store wins and repeats are acknowledged without being processed again.
/// </summary>
public interface IWebhookInbox
{
    /// <returns>False when this event was already received.</returns>
    Task<bool> TryRecordAsync(string provider, string eventId, string payloadJson, CancellationToken cancellationToken = default);

    Task MarkProcessedAsync(string provider, string eventId, CancellationToken cancellationToken = default);
}
