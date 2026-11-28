using System.Text.Json;
using StyleStore.Catalog.Domain;

namespace StyleStore.Catalog.Infrastructure;

/// <summary>
/// The product types the store starts with (reference data, created by the migration). Owners can add and edit types in the
/// admin; these ids are fixed so the migration is repeatable.
/// </summary>
internal static class ProductTypeSeed
{
    private static readonly string[] Letter = ["XS", "S", "M", "L", "XL", "XXL", "3XL"];
    private static readonly string[] Waist = ["28", "30", "32", "34", "36", "38", "40"];
    private static readonly string[] Shoe = ["UK6", "UK7", "UK8", "UK9", "UK10", "UK11", "UK12"];

    private static readonly string[] Seasons = ["All season", "Summer", "Winter", "Monsoon"];
    private static readonly string[] Occasions = ["Casual", "Work", "Formal", "Party", "Sport"];

    public static readonly ProductType[] All =
    [
        Type("00000000-0000-0000-0000-00000000a001", "shirt", "Shirt", Letter, true, "6205", 0, ["Slim", "Regular", "Relaxed", "Oversized"]),
        Type("00000000-0000-0000-0000-00000000a002", "t-shirt", "T-shirt", Letter, true, "6109", 1, ["Slim", "Regular", "Oversized"]),
        Type("00000000-0000-0000-0000-00000000a003", "jeans", "Jeans", Waist, true, "6203", 2, ["Skinny", "Slim", "Straight", "Tapered", "Relaxed", "Bootcut"]),
        Type("00000000-0000-0000-0000-00000000a004", "trousers", "Trousers", Waist, true, "6203", 3, ["Slim", "Regular", "Tapered", "Relaxed"]),
        Type("00000000-0000-0000-0000-00000000a005", "jacket", "Jacket", Letter, true, "6201", 4, ["Slim", "Regular", "Relaxed"]),
        Type("00000000-0000-0000-0000-00000000a006", "shoes", "Shoes", Shoe, false, "6403", 5, ["Regular", "Wide"]),
    ];

    private static ProductType Type(string id, string slug, string name, string[] sizes, bool sizeChart, string hsn, int order, string[] fits) => new()
    {
        Id = Guid.Parse(id),
        Slug = slug,
        Name = name,
        Sizes = sizes,
        RequiresSizeChart = sizeChart,
        HsnCode = hsn,
        SortOrder = order,
        AttributeSchemaJson = JsonSerializer.Serialize(new
        {
            fields = new object[]
            {
                new { key = "fit", label = "Fit", type = "select", options = fits, required = true },
                new { key = "material", label = "Material", type = "text", required = true },
                new { key = "care", label = "Care", type = "text", required = false },
                new { key = "occasion", label = "Occasion", type = "select", options = Occasions, required = false },
                new { key = "season", label = "Season", type = "select", options = Seasons, required = false },
            },
        }),
    };
}
