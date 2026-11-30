namespace StyleStore.Orders.Domain;

/// <summary>Order statuses (LLD section 10). Status changes only through named transitions, each with an order_events row.</summary>
public static class OrderStatuses
{
    public const string AwaitingConfirmation = "awaiting_confirmation";
    public const string Confirmed = "confirmed";
    public const string Packed = "packed";
    public const string Shipped = "shipped";
    public const string OutForDelivery = "out_for_delivery";
    public const string Delivered = "delivered";
    public const string DeliveryFailed = "delivery_failed";
    public const string RtoInitiated = "rto_initiated";
    public const string RtoDelivered = "rto_delivered";
    public const string Completed = "completed";
    public const string Cancelled = "cancelled";

    public static readonly string[] All =
    [
        AwaitingConfirmation, Confirmed, Packed, Shipped, OutForDelivery, Delivered, DeliveryFailed, RtoInitiated, RtoDelivered, Completed, Cancelled,
    ];
}

public static class PaymentMethods
{
    public const string Prepaid = "prepaid";
    public const string Cod = "cod";
}

/// <summary>An order (orders.orders). Money in paise; the address is a snapshot so later edits do not change it.</summary>
public sealed class Order
{
    public Guid Id { get; set; }

    /// <summary>"SS-" and six digits from orders.order_number_seq.</summary>
    public required string Number { get; set; }

    public Guid CustomerId { get; set; }

    public required string Status { get; set; }

    public required string PaymentMethod { get; set; }

    /// <summary>Sum of line prices before the coupon.</summary>
    public long SubtotalMinor { get; set; }

    public long DiscountMinor { get; set; }

    public long ShippingMinor { get; set; }

    public long CodFeeMinor { get; set; }

    /// <summary>GST included in the line amounts.</summary>
    public long TaxMinor { get; set; }

    /// <summary>What the customer pays: subtotal − discount + shipping + COD fee.</summary>
    public long TotalMinor { get; set; }

    public required string ShippingAddressJson { get; set; }

    public string? CouponCode { get; set; }

    public Guid? CheckoutSessionId { get; set; }

    public DateTimeOffset PlacedAt { get; set; }

    public int Version { get; set; }
}

/// <summary>A line of an order with everything needed later (invoice, returns) copied at the time of purchase.</summary>
public sealed class OrderItem
{
    public Guid Id { get; set; }

    public Guid OrderId { get; set; }

    public Guid VariantId { get; set; }

    /// <summary>Not in the LLD's reference block; added in M5 so order pages can link to the product.</summary>
    public Guid ProductId { get; set; }

    public required string Sku { get; set; }

    public required string Title { get; set; }

    public required string Colour { get; set; }

    public required string Size { get; set; }

    public required string HsnCode { get; set; }

    public long UnitPriceMinor { get; set; }

    public int Quantity { get; set; }

    /// <summary>This line's share of the coupon discount.</summary>
    public long DiscountMinor { get; set; }

    public decimal TaxRate { get; set; }

    public long TaxMinor { get; set; }
}

/// <summary>One status change (orders.order_events). <see cref="FromStatus"/> is null for the order's first status.</summary>
public sealed class OrderEvent
{
    public long Id { get; set; }

    public Guid OrderId { get; set; }

    public string? FromStatus { get; set; }

    public required string ToStatus { get; set; }

    /// <summary>"customer", "system", "admin:{id}" or "razorpay".</summary>
    public required string Actor { get; set; }

    public string? Note { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Checkout session statuses.</summary>
public static class SessionStatuses
{
    /// <summary>Stock is reserved and the shopper can pay.</summary>
    public const string Open = "open";

    /// <summary>The order was created.</summary>
    public const string Completed = "completed";

    /// <summary>Passed its expiry, or replaced by a newer session; its stock was released.</summary>
    public const string Expired = "expired";

    /// <summary>The payment provider could not take the payment; stock released.</summary>
    public const string Failed = "failed";
}

/// <summary>
/// A started checkout (orders.checkout_sessions, LLD section 8): prices fixed and stock reserved for 15 minutes. Lines and
/// totals are JSON snapshots so the order is created from exactly what the shopper agreed to.
/// </summary>
public sealed class CheckoutSession
{
    public Guid Id { get; set; }

    public Guid CustomerId { get; set; }

    public Guid CartId { get; set; }

    public required string LinesJson { get; set; }

    public required string TotalsJson { get; set; }

    public required string PaymentMethod { get; set; }

    public required string Status { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    // Not in the LLD's one-line description of this table; added in M5 because the order needs them.
    public required string AddressJson { get; set; }

    public string? CouponCode { get; set; }

    /// <summary>COD only: the order waits for the customer's confirmation (COD policy).</summary>
    public bool RequiresConfirmation { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
