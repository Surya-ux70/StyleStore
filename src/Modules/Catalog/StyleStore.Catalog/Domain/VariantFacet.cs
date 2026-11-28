namespace StyleStore.Catalog.Domain;

/// <summary>One searchable facet value of a variant (key "size", value "M"). Rebuilt by the FacetProjector.</summary>
public sealed class VariantFacet
{
    public Guid VariantId { get; set; }

    public Variant? Variant { get; set; }

    public Guid ProductId { get; set; }

    public required string Key { get; set; }

    public required string Value { get; set; }

    public bool InStock { get; set; }
}
