namespace StyleStore.Shipping.Domain;

/// <summary>
/// shipping.pincodes (LLD section 8): what the shipping provider last said about one Indian pincode. Rows are refreshed
/// when older than <see cref="Serviceability.ServiceabilityService.MaxAge"/>. <see cref="StateCode"/> is the two-letter
/// state or union territory code (ISO 3166-2:IN, e.g. KA); unknown pincodes are kept as not serviceable.
/// </summary>
public sealed class Pincode
{
    public required string Code { get; set; }

    public string? City { get; set; }

    public string? StateCode { get; set; }

    public bool Serviceable { get; set; }

    public bool Cod { get; set; }

    public int? EtaDaysMin { get; set; }

    public int? EtaDaysMax { get; set; }

    /// <summary>Share of COD orders to this pincode returned undelivered (filled from M6; drives the COD policy).</summary>
    public decimal? RtoRate { get; set; }

    public DateTimeOffset RefreshedAt { get; set; }
}
