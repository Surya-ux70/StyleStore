using System.Text.Json;

namespace StyleStore.Catalog.Queries;

public sealed record BrandRef(string Name, string Slug);

public sealed record CategoryRef(string Slug, string Name);

public sealed record DetailColour(Guid Id, string Name, string SwatchHex);

public sealed record DetailMedia(
    Guid Id, Guid? ColourId, string Kind, string Alt, int? Width, int? Height, string Key, JsonElement Variants);

/// <summary>A sellable combination. Price and stock are deliberately not here: they come live from the availability endpoint.</summary>
public sealed record DetailVariant(Guid Id, Guid ColourId, string Size);

public sealed record SizeChartInfo(string Name, JsonElement Measurements);

/// <summary>
/// Static product-page data (cacheable). <see cref="PriceMinor"/> and <see cref="CompareAtMinor"/> are the
/// cheapest active variant's, for first paint and SEO; shoppers get the live numbers from availability.
/// </summary>
public sealed record ProductDetail(
    Guid Id,
    string Slug,
    string Title,
    string Description,
    string ProductType,
    BrandRef? Brand,
    JsonElement Attributes,
    string? ModelInfo,
    string? SeoTitle,
    string? SeoDescription,
    DateTimeOffset? PublishedAt,
    long PriceMinor,
    long? CompareAtMinor,
    IReadOnlyList<CategoryRef> Categories,
    IReadOnlyList<DetailColour> Colours,
    IReadOnlyList<string> Sizes,
    IReadOnlyList<DetailVariant> Variants,
    IReadOnlyList<DetailMedia> Media,
    SizeChartInfo? SizeChart);

/// <summary>Stock as shoppers see it. <see cref="Left"/> is only filled when <see cref="Stock"/> is "low".</summary>
public sealed record VariantAvailability(
    Guid VariantId, Guid ColourId, string Size, long PriceMinor, long? CompareAtMinor, string Stock, int? Left);

public sealed record AvailabilityResult(IReadOnlyList<VariantAvailability> Variants);
