namespace StyleStore.Catalog.Domain;

public sealed class Product
{
    public Guid Id { get; set; }

    public required string Slug { get; set; }

    public required string Title { get; set; }

    public string Description { get; set; } = "";

    /// <summary>shirt, trousers, shoes ... (plain text; there is no product-types table in the LLD).</summary>
    public required string ProductType { get; set; }

    /// <summary>Free tags for collection rules and search ("linen", "summer"). Lower case.</summary>
    public string[] Tags { get; set; } = [];

    public Guid? BrandId { get; set; }

    public Brand? Brand { get; set; }

    /// <summary>HSN code, used for GST.</summary>
    public required string HsnCode { get; set; }

    /// <summary>Raw JSON in a jsonb column: material, fit, care, season.</summary>
    public string AttributesJson { get; set; } = "{}";

    public string? ModelInfo { get; set; }

    public Guid? SizeChartId { get; set; }

    public SizeChart? SizeChart { get; set; }

    public ProductStatus Status { get; set; } = ProductStatus.Draft;

    public DateTimeOffset? PublishedAt { get; set; }

    public string? SeoTitle { get; set; }

    public string? SeoDescription { get; set; }

    /// <summary>Units sold, used by the "popular" sort. Orders increment it from M5; the seed fills it with sample values.</summary>
    public int SalesCount { get; set; }

    /// <summary>Set by the database default (now()).</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Set by the database default on insert; commands that edit a product must set it.</summary>
    public DateTimeOffset UpdatedAt { get; set; }

    public List<Colour> Colours { get; } = [];

    public List<Variant> Variants { get; } = [];

    public List<Media> Media { get; } = [];

    public List<ProductCategory> Categories { get; } = [];
}
