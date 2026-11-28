namespace StyleStore.Catalog.Domain;

public sealed class Colour
{
    public Guid Id { get; set; }

    public Guid ProductId { get; set; }

    public Product? Product { get; set; }

    public required string Name { get; set; }

    /// <summary>"#RRGGBB" (char(7)).</summary>
    public required string SwatchHex { get; set; }

    public int SortOrder { get; set; }
}
