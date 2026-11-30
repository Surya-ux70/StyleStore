namespace StyleStore.Identity.Domain;

/// <summary>A saved delivery address (identity.addresses). Each customer has at most one default address.</summary>
public sealed class Address
{
    public Guid Id { get; set; }

    public Guid CustomerId { get; set; }

    /// <summary>Who receives the parcel.</summary>
    public required string Name { get; set; }

    /// <summary>The receiver's mobile number in E.164 form (+91 and ten digits), for the courier.</summary>
    public required string Phone { get; set; }

    public required string Line1 { get; set; }

    public string? Line2 { get; set; }

    public string? Landmark { get; set; }

    public required string City { get; set; }

    /// <summary>Two-letter state or union territory code (ISO 3166-2:IN).</summary>
    public required string StateCode { get; set; }

    public required string Pincode { get; set; }

    public bool IsDefault { get; set; }

    /// <summary>Keeps the list in the order addresses were added. Not in the LLD's reference block; added in M5.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
