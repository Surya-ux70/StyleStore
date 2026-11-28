namespace StyleStore.Api.Seeding;

/// <summary>One product category and everything the seeder needs to invent believable products for it.</summary>
internal sealed record CategorySeed(
    string Slug,
    string Name,
    string ProductType,
    string SkuCode,
    string HsnCode,
    int WeightGrams,
    int MinRupees,
    int MaxRupees,
    string[] Sizes,
    string[] Titles,
    string[] Materials,
    string[] Fits,
    Func<int, string, Dictionary<string, double>> Measurements);

/// <summary>
/// Curated sample data. Titles are chosen so that only jeans contain the words "jeans" or "denim",
/// and no title contains a colour name, so search and filter tests stay unambiguous.
/// </summary>
internal static class SeedData
{
    private static readonly string[] LetterSizes = ["S", "M", "L", "XL", "XXL"];
    private static readonly string[] JacketSizes = ["S", "M", "L", "XL"];
    private static readonly string[] WaistSizes = ["30", "32", "34", "36", "38"];
    private static readonly string[] ShoeSizes = ["UK6", "UK7", "UK8", "UK9", "UK10", "UK11"];

    public static readonly (string Name, string Hex)[] Palette =
    [
        ("Black", "#111111"),
        ("White", "#F5F5F5"),
        ("Navy", "#1F2A44"),
        ("Grey", "#8A8D91"),
        ("Charcoal", "#36454F"),
        ("Olive", "#556B2F"),
        ("Beige", "#D8C3A5"),
        ("Maroon", "#6D1F2B"),
        ("Blue", "#2F5D9E"),
        ("Light Blue", "#A9C7E8"),
        ("Brown", "#6B4423"),
        ("Khaki", "#BDB76B"),
    ];

    public static readonly CategorySeed[] Categories =
    [
        new("shirts", "Shirts", "shirt", "SHI", "6205", 250, 799, 1999, LetterSizes,
            ["Oxford Button-Down Shirt", "Slim Fit Poplin Shirt", "Linen Blend Casual Shirt", "Classic Fit Formal Shirt",
             "Checked Flannel Shirt", "Mandarin Collar Shirt", "Striped Cotton Shirt", "Chambray Western Shirt",
             "Printed Resort Shirt", "Cuban Collar Shirt"],
            ["Cotton", "Cotton Poplin", "Linen Blend", "Flannel", "Chambray"],
            ["Slim", "Regular", "Relaxed"],
            (i, _) => new() { ["chest_cm"] = 92 + (6 * i), ["length_cm"] = 68 + (2 * i), ["sleeve_cm"] = 61 + i }),

        new("t-shirts", "T-Shirts", "t-shirt", "TEE", "6109", 180, 399, 899, LetterSizes,
            ["Essential Crew Neck T-Shirt", "Oversized Graphic T-Shirt", "Slim Fit V-Neck T-Shirt", "Striped Polo T-Shirt",
             "Henley Neck T-Shirt", "Pocket Crew T-Shirt", "Raglan Sleeve T-Shirt", "Washed Boxy T-Shirt",
             "Ribbed Muscle T-Shirt", "Printed Typography T-Shirt"],
            ["Cotton Jersey", "Organic Cotton", "Cotton Blend", "Slub Cotton"],
            ["Regular", "Oversized", "Slim"],
            (i, _) => new() { ["chest_cm"] = 90 + (6 * i), ["length_cm"] = 66 + (2 * i) }),

        new("jeans", "Jeans", "jeans", "JNS", "6203", 650, 1299, 2499, WaistSizes,
            ["Slim Fit Stretch Jeans", "Straight Fit Classic Jeans", "Tapered Fit Washed Jeans", "Relaxed Fit Carpenter Jeans",
             "Skinny Fit Comfort Jeans", "Bootcut Vintage Jeans", "Loose Fit Baggy Jeans", "Distressed Slim Jeans",
             "Ripped Knee Jeans", "Light Wash Straight Jeans"],
            ["Stretch Denim", "Rigid Denim", "Cotton Denim", "Comfort Denim"],
            ["Slim", "Straight", "Tapered", "Relaxed", "Skinny"],
            (_, size) => new() { ["waist_cm"] = Math.Round(int.Parse(size) * 2.54, 1), ["inseam_cm"] = 81 }),

        new("trousers", "Trousers", "trousers", "TRS", "6203", 500, 999, 1999, WaistSizes,
            ["Slim Fit Chinos", "Pleated Formal Trousers", "Tapered Cargo Trousers", "Relaxed Linen Trousers",
             "Stretch Chino Trousers", "Straight Fit Corduroy Trousers", "Jogger Fit Trousers", "Textured Smart Trousers",
             "Wide Leg Pleated Trousers", "Drawstring Lounge Trousers"],
            ["Cotton Twill", "Linen Blend", "Corduroy", "Polyester Blend", "Stretch Cotton"],
            ["Slim", "Regular", "Tapered", "Relaxed"],
            (_, size) => new() { ["waist_cm"] = Math.Round(int.Parse(size) * 2.54, 1), ["inseam_cm"] = 79 }),

        new("jackets", "Jackets", "jacket", "JKT", "6201", 900, 1999, 4999, JacketSizes,
            ["Classic Bomber Jacket", "Quilted Puffer Jacket", "Harrington Jacket", "Faux Leather Biker Jacket",
             "Lightweight Coach Jacket", "Wool Blend Overcoat", "Utility Overshirt Jacket", "Hooded Windcheater Jacket",
             "Corduroy Trucker Jacket", "Varsity Jacket"],
            ["Nylon", "Wool Blend", "Faux Leather", "Cotton Twill", "Corduroy"],
            ["Regular", "Slim", "Relaxed"],
            (i, _) => new() { ["chest_cm"] = 98 + (6 * i), ["length_cm"] = 68 + (2 * i), ["sleeve_cm"] = 63 + i }),

        new("shoes", "Shoes", "shoes", "SHO", "6403", 800, 1499, 3999, ShoeSizes,
            ["Low-Top Canvas Sneakers", "Leather Derby Shoes", "Suede Chelsea Boots", "Chunky Running Sneakers",
             "Slip-On Loafers", "Penny Loafers", "Leather Oxford Shoes", "High-Top Sneakers", "Casual Boat Shoes",
             "Sports Training Shoes"],
            ["Leather", "Canvas", "Suede", "Mesh", "Synthetic"],
            ["Regular", "Wide"],
            (i, _) => new() { ["foot_length_cm"] = Math.Round(24.5 + (0.8 * i), 1) }),
    ];
}
