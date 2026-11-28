using System.Text.Json;
using StyleStore.Catalog.Domain;
using StyleStore.Inventory.Domain;
using StyleStore.Persistence;
using StyleStore.Platform.Domain;
using StyleStore.SharedKernel;

namespace StyleStore.Api.Seeding;

/// <summary>What the seeder created, for the command's summary line and for tests.</summary>
public sealed record SeedSummary(
    int Categories, int SizeCharts, int Products, int Colours, int Variants,
    int Media, int StockRows, int Movements, int Collections, int OutboxMessages)
{
    public override string ToString() =>
        $"{Categories} categories, {SizeCharts} size charts, {Products} products, {Colours} colours, " +
        $"{Variants} variants, {Media} images, {StockRows} stock rows, {Movements} stock movements, " +
        $"{Collections} collections, {OutboxMessages} ProductChanged events queued";
}

/// <summary>
/// Builds a believable sample catalog (build plan M1): 6 categories x 10 products, 2-4 colours each,
/// letter or numeric sizes, random stock, placeholder images, 3 collections and one size chart per
/// category. Output depends only on the random seed, so the same seed gives the same catalog.
/// It also queues one ProductChanged outbox event per product so the FacetProjector builds the facets.
/// </summary>
public sealed class CatalogSeeder(CommerceDbContext db, IClock clock, int randomSeed = CatalogSeeder.DefaultRandomSeed)
{
    public const int DefaultRandomSeed = 20261128;
    private const int ProductsPerCategory = 10;
    private const int CollectionSize = 12;

    private static readonly string[] Seasons = ["SS26", "AW26", "All season"];

    public async Task<SeedSummary> SeedAsync(CancellationToken cancellationToken = default)
    {
        var rng = new Random(randomSeed);
        var now = clock.UtcNow;
        var barcodes = new HashSet<string>();

        var brand = new Brand
        {
            Id = Guid.CreateVersion7(),
            Name = "StyleStore",
            Slug = "stylestore",
            Story = "Everyday menswear, made to be worn on repeat.",
        };
        var categories = new List<Category>();
        var charts = new List<SizeChart>();
        var products = new List<Product>();
        var productCategories = new List<ProductCategory>();
        var colours = new List<Colour>();
        var variants = new List<Variant>();
        var media = new List<Media>();
        var stock = new List<StockItem>();
        var movements = new List<StockMovement>();
        var seeded = new List<(Product Product, string CategorySlug)>();

        var productNumber = 0;
        for (var ci = 0; ci < SeedData.Categories.Length; ci++)
        {
            var cat = SeedData.Categories[ci];
            var category = new Category { Id = Guid.CreateVersion7(), Slug = cat.Slug, Name = cat.Name, SortOrder = ci };
            var chart = new SizeChart
            {
                Id = Guid.CreateVersion7(),
                Name = $"{cat.Name} size chart",
                MeasurementsJson = JsonSerializer.Serialize(
                    cat.Sizes.Select((size, i) => (size, i)).ToDictionary(x => x.size, x => cat.Measurements(x.i, x.size))),
            };
            categories.Add(category);
            charts.Add(chart);

            for (var n = 0; n < ProductsPerCategory; n++)
            {
                productNumber++;
                var title = cat.Titles[n];
                var material = Pick(rng, cat.Materials);
                var fit = Pick(rng, cat.Fits);
                var rupees = RoundedPriceRupees(rng.Next(cat.MinRupees, cat.MaxRupees + 1));
                var priceMinor = Money.FromRupees(rupees).Minor;
                long? compareAtMinor = rng.NextDouble() < 0.4
                    ? Money.FromRupees(RoundedPriceRupees((int)Math.Ceiling(rupees * 1.3))).Minor
                    : null;

                var product = new Product
                {
                    Id = Guid.CreateVersion7(),
                    Slug = Slugify(title),
                    Title = title,
                    Description = $"{title} in {material.ToLowerInvariant()}. {fit} fit, built for everyday wear.",
                    ProductType = cat.ProductType,
                    BrandId = brand.Id,
                    HsnCode = cat.HsnCode,
                    AttributesJson = JsonSerializer.Serialize(new Dictionary<string, string>
                    {
                        ["material"] = material,
                        ["fit"] = fit,
                        ["care"] = "Machine wash cold, do not bleach",
                        ["season"] = Pick(rng, Seasons),
                    }),
                    ModelInfo = cat.Slug == "shoes" ? null : $"Model is 6'1\", wears {cat.Sizes[1]}",
                    SizeChartId = chart.Id,
                    Status = ProductStatus.Active,
                    PublishedAt = now.AddDays(-rng.Next(1, 120)).AddMinutes(-rng.Next(0, 1440)),
                    SeoTitle = $"{title} | StyleStore",
                    SeoDescription = $"Shop the {title} online. Free returns on every order.",
                    SalesCount = (int)(Math.Pow(rng.NextDouble(), 2.5) * 800),
                };
                products.Add(product);
                seeded.Add((product, cat.Slug));
                productCategories.Add(new ProductCategory { ProductId = product.Id, CategoryId = category.Id });

                var productColours = PickColours(rng, rng.Next(2, 5), withBlack: productNumber % 2 == 0);
                for (var colourIndex = 0; colourIndex < productColours.Count; colourIndex++)
                {
                    var (colourName, hex) = productColours[colourIndex];
                    var colour = new Colour
                    {
                        Id = Guid.CreateVersion7(),
                        ProductId = product.Id,
                        Name = colourName,
                        SwatchHex = hex,
                        SortOrder = colourIndex,
                    };
                    colours.Add(colour);
                    AddMedia(media, product, colour, cat, colourIndex == 0);

                    for (var si = 0; si < cat.Sizes.Length; si++)
                    {
                        var size = cat.Sizes[si];
                        var variant = new Variant
                        {
                            Id = Guid.CreateVersion7(),
                            ProductId = product.Id,
                            ColourId = colour.Id,
                            Size = size,
                            SizeSort = si,
                            Sku = $"SS-{cat.SkuCode}-{productNumber:000}-{ColourCode(colourName)}-{size}",
                            Barcode = NextBarcode(rng, barcodes),
                            PriceMinor = priceMinor,
                            CompareAtMinor = compareAtMinor,
                            WeightGrams = cat.WeightGrams + (si * 10),
                        };
                        variants.Add(variant);

                        var onHand = RollStock(rng);
                        if (cat.Slug == "shirts" && colourName == "Black" && size == "M")
                        {
                            // Guarantees the build-plan acceptance query (shirts, size M, black) has results.
                            onHand = Math.Max(onHand, 5);
                        }

                        stock.Add(new StockItem { VariantId = variant.Id, OnHand = onHand });
                        if (onHand > 0)
                        {
                            movements.Add(new StockMovement { VariantId = variant.Id, Delta = onHand, Reason = "adjustment" });
                        }
                    }
                }
            }
        }

        var collections = new List<Collection>();
        var collectionProducts = new List<CollectionProduct>();
        AddCollection(collections, collectionProducts, "new-arrivals", "New Arrivals",
            seeded.OrderByDescending(x => x.Product.PublishedAt).ThenBy(x => x.Product.Slug).Take(CollectionSize).Select(x => x.Product));
        AddCollection(collections, collectionProducts, "bestsellers", "Bestsellers",
            seeded.OrderByDescending(x => x.Product.SalesCount).ThenBy(x => x.Product.Slug).Take(CollectionSize).Select(x => x.Product));
        AddCollection(collections, collectionProducts, "workwear-essentials", "Workwear Essentials",
            seeded.Where(x => x.CategorySlug == "shirts").Take(CollectionSize / 2)
                .Concat(seeded.Where(x => x.CategorySlug == "trousers").Take(CollectionSize / 2))
                .Select(x => x.Product));

        var outbox = products.Select(p => new OutboxMessage
        {
            Id = Guid.CreateVersion7(),
            Type = "ProductChanged",
            PayloadJson = JsonSerializer.Serialize(new { productId = p.Id }),
            OccurredAt = now,
        }).ToList();

        db.Add(brand);
        db.AddRange(categories);
        db.AddRange(charts);
        db.AddRange(products);
        db.AddRange(productCategories);
        db.AddRange(colours);
        db.AddRange(variants);
        db.AddRange(media);
        db.AddRange(stock);
        db.AddRange(movements);
        db.AddRange(collections);
        db.AddRange(collectionProducts);
        db.AddRange(outbox);
        await db.SaveChangesAsync(cancellationToken);

        return new SeedSummary(
            categories.Count, charts.Count, products.Count, colours.Count, variants.Count,
            media.Count, stock.Count, movements.Count, collections.Count, outbox.Count);
    }

    private static void AddCollection(
        List<Collection> collections, List<CollectionProduct> links, string slug, string title, IEnumerable<Product> members)
    {
        var collection = new Collection { Id = Guid.CreateVersion7(), Slug = slug, Title = title, IsManual = true };
        collections.Add(collection);
        var position = 0;
        foreach (var product in members)
        {
            links.Add(new CollectionProduct { CollectionId = collection.Id, ProductId = product.Id, Position = ++position });
        }
    }

    private static void AddMedia(List<Media> media, Product product, Colour colour, CategorySeed cat, bool firstColour)
    {
        var kinds = firstColour
            ? new[] { MediaKind.Packshot, MediaKind.Model, MediaKind.Detail }
            : [MediaKind.Packshot];
        for (var i = 0; i < kinds.Length; i++)
        {
            var name = $"{cat.ProductType}-{Slugify(colour.Name)}-{kinds[i].ToString().ToLowerInvariant()}";
            media.Add(new Media
            {
                Id = Guid.CreateVersion7(),
                ProductId = product.Id,
                ColourId = colour.Id,
                Kind = kinds[i],
                OriginalKey = $"placeholders/{name}.jpg",
                VariantKeysJson = JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, string>>
                {
                    ["card"] = new() { ["avif"] = $"placeholders/card/{name}.avif", ["webp"] = $"placeholders/card/{name}.webp" },
                    ["zoom"] = new() { ["avif"] = $"placeholders/zoom/{name}.avif", ["webp"] = $"placeholders/zoom/{name}.webp" },
                }),
                Width = 1200,
                Height = 1600,
                Alt = $"{product.Title} in {colour.Name}",
                SortOrder = i,
                Status = MediaStatus.Ready,
            });
        }
    }

    /// <summary>About 12% out of stock, 18% low (1-3), the rest 4-25.</summary>
    private static int RollStock(Random rng)
    {
        var roll = rng.NextDouble();
        return roll < 0.12 ? 0 : roll < 0.30 ? rng.Next(1, 4) : rng.Next(4, 26);
    }

    /// <summary>Whole-rupee price ending in 99, for example 1299.</summary>
    private static int RoundedPriceRupees(int rupees) => (((rupees + 50) / 100) * 100) - 1;

    private static List<(string Name, string Hex)> PickColours(Random rng, int count, bool withBlack)
    {
        var shuffled = SeedData.Palette.OrderBy(_ => rng.Next()).ToList();
        if (withBlack)
        {
            var black = shuffled.Single(c => c.Name == "Black");
            shuffled.Remove(black);
            shuffled.Insert(0, black);
        }

        return shuffled.Take(count).ToList();
    }

    private static string NextBarcode(Random rng, HashSet<string> used)
    {
        while (true)
        {
            var code = Ean13.WithCheckDigit("890" + rng.NextInt64(0, 1_000_000_000).ToString("D9"));
            if (used.Add(code))
            {
                return code;
            }
        }
    }

    private static string ColourCode(string colourName) =>
        new string(colourName.Where(char.IsLetter).Take(3).ToArray()).ToUpperInvariant();

    private static string Pick(Random rng, string[] items) => items[rng.Next(items.Length)];

    private static string Slugify(string text)
    {
        var chars = text.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray();
        return string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
    }
}
