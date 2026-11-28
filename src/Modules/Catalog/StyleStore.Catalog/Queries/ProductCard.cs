using System.Text.Json;

namespace StyleStore.Catalog.Queries;

public sealed record ColourSwatch(string Name, string SwatchHex);

/// <summary>The product's lead image; <see cref="Variants"/> holds the generated sizes, e.g. {"card":{"avif":"...","webp":"..."}}.</summary>
public sealed record CardImage(string Key, string Alt, JsonElement Variants);

/// <summary>
/// What a product tile needs. PriceMinor is the cheapest variant that matches the filters, in paise. Image is the first photo
/// of the first colour (in the admin's order); HoverImage the second photo of that colour, shown on hover or swipe (LLD
/// page anatomy), or null when there is only one.
/// </summary>
public sealed record ProductCard(
    Guid Id,
    string Slug,
    string Title,
    long PriceMinor,
    long? CompareAtMinor,
    CardImage? Image,
    CardImage? HoverImage,
    IReadOnlyList<ColourSwatch> Colours);

public sealed record ProductPage(IReadOnlyList<ProductCard> Items, string? NextCursor, long Total);

public sealed record FacetValue(string Value, string Label, long Count);

public sealed record Facet(string Key, IReadOnlyList<FacetValue> Values);

public sealed record FacetResult(IReadOnlyList<Facet> Facets);
