namespace StyleStore.Orders.Checkout;

/// <summary>POST /checkout/sessions. <see cref="ExpectedTotalMinor"/> is the total the shopper saw; if it changed the answer is PRICE_CHANGED.</summary>
public sealed record StartCheckoutRequest(Guid? AddressId, string? PaymentMethod, long? ExpectedTotalMinor);

/// <summary>Totals fixed for the session (also stored as orders.checkout_sessions.totals).</summary>
public sealed record CheckoutTotals(
    long MrpMinor, long SubtotalMinor, long DiscountMinor, long ShippingMinor, long CodFeeMinor, long TaxMinor, long TotalMinor, string? CouponCode);

/// <summary>A line fixed for the session (stored in orders.checkout_sessions.lines); the order items are copied from these.</summary>
public sealed record SessionLine(
    Guid VariantId, Guid ProductId, string Title, string Colour, string Size, string Sku, string HsnCode, int Quantity, long UnitPriceMinor,
    long? CompareAtMinor, long DiscountMinor, decimal TaxRate, long TaxMinor, long LineTotalMinor);

public sealed record RazorpayPrefill(string? Name, string Contact, string? Email);

/// <summary>What the browser needs to open Razorpay Checkout.</summary>
public sealed record RazorpayCheckout(string KeyId, string OrderId, long AmountMinor, string Currency, string Name, RazorpayPrefill Prefill);

/// <summary>The answer to POST /checkout/sessions (LLD: {sessionId, totals, razorpay?}).</summary>
public sealed record CheckoutSessionResponse(
    Guid SessionId, DateTimeOffset ExpiresAt, string PaymentMethod, CheckoutTotals Totals, IReadOnlyList<SessionLine> Lines, DateOnly? EtaFrom,
    DateOnly? EtaTo, bool RequiresConfirmation, RazorpayCheckout? Razorpay);

/// <summary>An endpoint answer as data, so it can be stored with its Idempotency-Key and replayed exactly.</summary>
public sealed record CheckoutAnswer(int StatusCode, object Body, bool IsProblem = false, bool Retryable = false);
