namespace StyleStore.Payments.Domain;

public static class PaymentStatuses
{
    public const string Created = "created";
    public const string Authorized = "authorized";
    public const string Captured = "captured";
    public const string Failed = "failed";
    public const string Refunded = "refunded";
    public const string PartiallyRefunded = "partially_refunded";
}

/// <summary>A payment attempt for a checkout session (payments.payments). Created with the provider order, before the shopper pays.</summary>
public sealed class Payment
{
    public Guid Id { get; set; }

    /// <summary>Set once the order exists.</summary>
    public Guid? OrderId { get; set; }

    public Guid CheckoutSessionId { get; set; }

    public string Provider { get; set; } = "razorpay";

    public string? ProviderOrderId { get; set; }

    public string? ProviderPaymentId { get; set; }

    /// <summary>upi, card, netbanking, wallet… as the provider reports it.</summary>
    public string? Method { get; set; }

    public long AmountMinor { get; set; }

    public required string Status { get; set; }

    // Not in the LLD's reference block; added in M5 for reconciliation and support.
    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Money sent back for a payment (payments.refunds).</summary>
public sealed class Refund
{
    public Guid Id { get; set; }

    public Guid PaymentId { get; set; }

    public Guid? ReturnId { get; set; }

    public long AmountMinor { get; set; }

    public string? ProviderRefundId { get; set; }

    /// <summary>pending, processed or failed.</summary>
    public required string Status { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
