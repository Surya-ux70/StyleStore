namespace StyleStore.Inventory.Domain;

/// <summary>Stored as 'active' | 'committed' | 'released'.</summary>
public enum ReservationStatus
{
    Active,
    Committed,
    Released,
}

/// <summary>Units held for a checkout session until it is paid, cancelled or expires.</summary>
public sealed class Reservation
{
    public Guid Id { get; set; }

    public Guid VariantId { get; set; }

    public int Quantity { get; set; }

    public Guid CheckoutSessionId { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public ReservationStatus Status { get; set; }
}
