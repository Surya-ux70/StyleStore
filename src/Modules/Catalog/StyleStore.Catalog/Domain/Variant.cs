namespace StyleStore.Catalog.Domain;

public sealed class Variant
{
    public Guid Id { get; set; }

    public Guid ProductId { get; set; }

    public Product? Product { get; set; }

    public Guid ColourId { get; set; }

    public Colour? Colour { get; set; }

    /// <summary>S, M, L, 30, 32, UK8 ...</summary>
    public required string Size { get; set; }

    public int SizeSort { get; set; }

    public required string Sku { get; set; }

    public string? Barcode { get; set; }

    /// <summary>Price in paise (integer, INR only). Must be greater than zero.</summary>
    public long PriceMinor { get; set; }

    /// <summary>Struck-through price in paise; never below <see cref="PriceMinor"/>.</summary>
    public long? CompareAtMinor { get; set; }

    public int WeightGrams { get; set; }

    public bool IsActive { get; set; } = true;
}
