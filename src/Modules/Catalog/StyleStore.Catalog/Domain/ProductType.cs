namespace StyleStore.Catalog.Domain;

/// <summary>
/// What kind of garment a product is (shirt, jeans, shoes ...): which attributes the editor asks for, which sizes exist,
/// whether a size chart is required to publish, and the usual HSN code. Products refer to it by slug.
/// </summary>
public sealed class ProductType
{
    public Guid Id { get; set; }

    /// <summary>Lower case, e.g. "t-shirt". Referenced by products.product_type.</summary>
    public required string Slug { get; set; }

    public required string Name { get; set; }

    /// <summary>
    /// The attribute fields, as JSON: {"fields":[{"key":"fit","label":"Fit","type":"select","options":["Slim","Regular"],"required":true}, ...]}.
    /// Types are "text" or "select". The editor renders a form from it and the API checks product attributes against it.
    /// </summary>
    public string AttributeSchemaJson { get; set; } = "{\"fields\":[]}";

    /// <summary>The sizes this type comes in, in display order (S, M, L ... or 30, 32 ...).</summary>
    public string[] Sizes { get; set; } = [];

    public bool RequiresSizeChart { get; set; }

    /// <summary>Default HSN code for new products of this type (GST).</summary>
    public string HsnCode { get; set; } = "";

    public int SortOrder { get; set; }
}
