using StyleStore.Api.Seeding;

namespace StyleStore.IntegrationTests;

/// <summary>Runs the real seed command once against an empty database (so it must migrate it too).</summary>
public sealed class SeededDatabaseFixture : IAsyncLifetime
{
    private TempDatabase? _database;

    public string ConnectionString => _database!.ConnectionString;

    public int? ExitCode { get; private set; }

    public string Output { get; private set; } = "";

    public string Error { get; private set; } = "";

    public async Task InitializeAsync()
    {
        _database = await TempDatabase.CreateAsync();
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        ExitCode = await SeedCommand.TryRunAsync(
            ["seed", "--connection", _database.ConnectionString], stdout, stderr, environmentName: "Development");
        Output = stdout.ToString();
        Error = stderr.ToString();
    }

    public async Task DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class SeededCollection : ICollectionFixture<SeededDatabaseFixture>
{
    public const string Name = "seeded";
}

[Collection(SeededCollection.Name)]
public class SeedTests(SeededDatabaseFixture seeded)
{
    private static readonly Dictionary<string, string> ExpectedSizes = new()
    {
        ["shirts"] = "S,M,L,XL,XXL",
        ["t-shirts"] = "S,M,L,XL,XXL",
        ["jeans"] = "30,32,34,36,38",
        ["trousers"] = "30,32,34,36,38",
        ["jackets"] = "S,M,L,XL",
        ["shoes"] = "UK6,UK7,UK8,UK9,UK10,UK11",
    };

    /// <summary>SQL fragment joining a product id expression to its category (alias "cat").</summary>
    private static string JoinCategory(string productIdExpression) =>
        $"JOIN catalog.product_categories pc ON pc.product_id = {productIdExpression} " +
        "JOIN catalog.categories cat ON cat.id = pc.category_id";

    private string Cs => seeded.ConnectionString;

    [Fact]
    public void The_command_succeeds_on_an_empty_database_and_reports_what_it_made()
    {
        Assert.Equal(0, seeded.ExitCode);
        Assert.Equal("", seeded.Error);
        Assert.Contains("Seeded 6 categories", seeded.Output);
        Assert.Contains("60 products", seeded.Output);
        Assert.Contains("60 ProductChanged events queued", seeded.Output);
    }

    [Fact]
    public async Task There_are_six_categories_in_the_planned_order()
    {
        var slugs = await TestDb.QueryAsync(Cs, "SELECT slug FROM catalog.categories ORDER BY sort_order", r => r.GetString(0));

        Assert.Equal(["shirts", "t-shirts", "jeans", "trousers", "jackets", "shoes"], slugs);
    }

    [Fact]
    public async Task There_are_sixty_active_published_products_ten_per_category()
    {
        var perCategory = await TestDb.QueryAsync(Cs,
            "SELECT cat.slug, count(*) FROM catalog.products p " + JoinCategory("p.id") +
            " WHERE p.status = 'active' AND p.published_at IS NOT NULL GROUP BY cat.slug ORDER BY 1",
            r => (r.GetString(0), r.GetInt64(1)));

        Assert.Equal(6, perCategory.Count);
        Assert.All(perCategory, c => Assert.Equal(10, c.Item2));
        Assert.Equal(60, await TestDb.ScalarAsync<long>(Cs, "SELECT count(DISTINCT slug) FROM catalog.products"));
    }

    [Fact]
    public async Task Every_product_has_two_to_four_colours()
    {
        var row = await TestDb.QueryAsync(Cs,
            "SELECT count(*), min(n), max(n) FROM (SELECT count(*) n FROM catalog.colours GROUP BY product_id) t",
            r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)));

        var (products, fewest, most) = row.Single();
        Assert.Equal(60, products);
        Assert.InRange(fewest, 2, 4);
        Assert.InRange(most, 2, 4);
        Assert.True(most > fewest, "Colour counts should vary between products.");
    }

    [Fact]
    public async Task Sizes_are_letters_waist_numbers_or_UK_shoe_sizes_by_category()
    {
        var sizes = await TestDb.QueryAsync(Cs,
            "SELECT cat, string_agg(size, ',' ORDER BY size_sort) FROM (SELECT DISTINCT cat.slug AS cat, v.size, v.size_sort " +
            "FROM catalog.variants v " + JoinCategory("v.product_id") +
            ") t GROUP BY cat",
            r => (r.GetString(0), r.GetString(1)));

        Assert.Equal(ExpectedSizes.OrderBy(x => x.Key), sizes.ToDictionary(x => x.Item1, x => x.Item2).OrderBy(x => x.Key));
    }

    [Fact]
    public async Task Every_product_has_a_variant_for_each_colour_and_size()
    {
        var mismatches = await TestDb.ScalarAsync<long>(Cs,
            """
            SELECT count(*) FROM (
              SELECT p.id,
                     (SELECT count(*) FROM catalog.colours c WHERE c.product_id = p.id) AS colours,
                     (SELECT count(*) FROM catalog.variants v WHERE v.product_id = p.id) AS variants,
                     (SELECT count(DISTINCT v.size) FROM catalog.variants v WHERE v.product_id = p.id) AS sizes
                FROM catalog.products p) t
            WHERE variants <> colours * sizes OR variants = 0
            """);

        Assert.Equal(0, mismatches);
    }

    [Fact]
    public async Task Prices_are_whole_rupees_ending_99_one_price_per_product_and_compare_at_is_never_lower()
    {
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(*) FROM catalog.variants WHERE price_minor % 10000 <> 9900 " +
            "OR (compare_at_minor IS NOT NULL AND (compare_at_minor % 10000 <> 9900 OR compare_at_minor < price_minor))"));
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(*) FROM (SELECT product_id FROM catalog.variants GROUP BY product_id " +
            "HAVING count(DISTINCT price_minor) > 1 OR count(DISTINCT compare_at_minor) > 1) t"));
        var withCompareAt = await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(DISTINCT product_id) FROM catalog.variants WHERE compare_at_minor IS NOT NULL");
        Assert.InRange(withCompareAt, 1, 59); // some products on sale, not all
    }

    [Theory]
    [InlineData("shirts", 799, 1999)]
    [InlineData("t-shirts", 399, 899)]
    [InlineData("jeans", 1299, 2499)]
    [InlineData("trousers", 999, 1999)]
    [InlineData("jackets", 1999, 4999)]
    [InlineData("shoes", 1499, 3999)]
    public async Task Prices_stay_inside_the_category_range(string category, int minRupees, int maxRupees)
    {
        var range = await TestDb.QueryAsync(Cs,
            "SELECT min(v.price_minor), max(v.price_minor) FROM catalog.variants v " +
            JoinCategory("v.product_id") +
            " WHERE cat.slug = @c",
            r => (r.GetInt64(0), r.GetInt64(1)), ("c", category));

        Assert.True(range.Single().Item1 >= (minRupees - 50) * 100L, $"{category} min price too low");
        Assert.True(range.Single().Item2 <= (maxRupees + 50) * 100L, $"{category} max price too high");
    }

    [Fact]
    public async Task Barcodes_are_unique_valid_EAN13_numbers_and_SKUs_follow_the_pattern()
    {
        var barcodes = await TestDb.QueryAsync(Cs, "SELECT barcode FROM catalog.variants", r => r.GetString(0));

        Assert.NotEmpty(barcodes);
        Assert.All(barcodes, b => Assert.True(Ean13.IsValid(b) && b.StartsWith("890"), $"Bad barcode {b}"));
        Assert.Equal(barcodes.Count, barcodes.Distinct().Count());
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs, "SELECT count(*) FROM catalog.variants WHERE sku !~ '^SS-[A-Z]{3}-[0-9]{3}-[A-Z]{3}-[A-Z0-9]+$'"));
    }

    [Fact]
    public async Task Every_variant_has_stock_with_a_realistic_spread()
    {
        var variants = await TestDb.ScalarAsync<long>(Cs, "SELECT count(*) FROM catalog.variants");
        Assert.Equal(variants, await TestDb.ScalarAsync<long>(Cs, "SELECT count(*) FROM inventory.stock"));
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs, "SELECT count(*) FROM inventory.stock WHERE reserved <> 0 OR on_hand NOT BETWEEN 0 AND 25"));

        var outOfStock = await TestDb.ScalarAsync<long>(Cs, "SELECT count(*) FROM inventory.stock WHERE on_hand = 0");
        var low = await TestDb.ScalarAsync<long>(Cs, "SELECT count(*) FROM inventory.stock WHERE on_hand BETWEEN 1 AND 3");
        Assert.InRange(outOfStock * 100 / variants, 5, 25);
        Assert.True(low > 0);
    }

    [Fact]
    public async Task Each_stocked_variant_has_an_opening_movement_that_matches_its_stock()
    {
        var stocked = await TestDb.ScalarAsync<long>(Cs, "SELECT count(*) FROM inventory.stock WHERE on_hand > 0");

        Assert.Equal(stocked, await TestDb.ScalarAsync<long>(Cs, "SELECT count(*) FROM inventory.movements WHERE reason = 'adjustment'"));
        Assert.Equal(
            await TestDb.ScalarAsync<long>(Cs, "SELECT sum(on_hand) FROM inventory.stock"),
            await TestDb.ScalarAsync<long>(Cs, "SELECT sum(delta) FROM inventory.movements"));
    }

    [Fact]
    public async Task Every_colour_has_a_ready_packshot_and_every_product_has_a_model_shot()
    {
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(*) FROM catalog.colours c WHERE NOT EXISTS " +
            "(SELECT 1 FROM catalog.media m WHERE m.colour_id = c.id AND m.kind = 'packshot')"));
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(*) FROM catalog.media WHERE status <> 'ready' OR width IS NULL OR height IS NULL " +
            "OR variant_keys->'card'->>'webp' IS NULL OR original_key NOT LIKE 'placeholders/%'"));
        Assert.Equal(60, await TestDb.ScalarAsync<long>(Cs, "SELECT count(DISTINCT product_id) FROM catalog.media WHERE kind = 'model'"));
    }

    [Fact]
    public async Task There_is_one_size_chart_per_category_covering_every_size_sold()
    {
        Assert.Equal(6, await TestDb.ScalarAsync<long>(Cs, "SELECT count(*) FROM catalog.size_charts"));
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(*) FROM catalog.products p " + JoinCategory("p.id") +
            " JOIN catalog.size_charts s ON s.id = p.size_chart_id WHERE s.name <> cat.name || ' size chart'"));
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(*) FROM catalog.variants v JOIN catalog.products p ON p.id = v.product_id " +
            "JOIN catalog.size_charts s ON s.id = p.size_chart_id WHERE NOT jsonb_exists(s.measurements, v.size)"));
    }

    [Fact]
    public async Task There_are_three_collections_of_twelve_with_contiguous_positions()
    {
        var rows = await TestDb.QueryAsync(Cs,
            "SELECT c.slug, count(*), min(cp.position), max(cp.position) FROM catalog.collections c " +
            "JOIN catalog.collection_products cp ON cp.collection_id = c.id GROUP BY c.slug ORDER BY 1",
            r => (r.GetString(0), r.GetInt64(1), r.GetInt32(2), r.GetInt32(3)));

        Assert.Equal(
            [("bestsellers", 12L, 1, 12), ("new-arrivals", 12L, 1, 12), ("workwear-essentials", 12L, 1, 12)],
            rows);
    }

    [Fact]
    public async Task Collections_hold_the_products_their_names_promise()
    {
        const string members = "FROM catalog.products p JOIN catalog.collection_products cp ON cp.product_id = p.id " +
                               "JOIN catalog.collections c ON c.id = cp.collection_id WHERE c.slug = @s";
        const string outsiders = "FROM catalog.products p WHERE p.id NOT IN (SELECT cp.product_id FROM catalog.collection_products cp " +
                                 "JOIN catalog.collections c ON c.id = cp.collection_id WHERE c.slug = @s)";

        Assert.True(
            await TestDb.ScalarAsync<DateTime>(Cs, "SELECT min(p.published_at) " + members, ("s", "new-arrivals")) >=
            await TestDb.ScalarAsync<DateTime>(Cs, "SELECT max(p.published_at) " + outsiders, ("s", "new-arrivals")),
            "new-arrivals must be the 12 newest products");
        Assert.True(
            await TestDb.ScalarAsync<int>(Cs, "SELECT min(p.sales_count) " + members, ("s", "bestsellers")) >=
            await TestDb.ScalarAsync<int>(Cs, "SELECT max(p.sales_count) " + outsiders, ("s", "bestsellers")),
            "bestsellers must be the 12 best-selling products");
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(*) FROM catalog.products p JOIN catalog.collection_products cp ON cp.product_id = p.id " +
            "JOIN catalog.collections c ON c.id = cp.collection_id " + JoinCategory("p.id") +
            " WHERE c.slug = 'workwear-essentials' AND cat.slug NOT IN ('shirts','trousers')"));
    }

    [Fact]
    public async Task Sales_counts_vary_and_every_product_has_the_four_attributes()
    {
        Assert.True(await TestDb.ScalarAsync<long>(Cs, "SELECT count(DISTINCT sales_count) FROM catalog.products") > 10);
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs, "SELECT count(*) FROM catalog.products WHERE sales_count < 0"));
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(*) FROM catalog.products WHERE NOT jsonb_exists_all(attributes, ARRAY['material','fit','care','season'])"));
    }

    [Fact]
    public async Task One_unprocessed_ProductChanged_event_is_queued_per_product()
    {
        Assert.Equal(60, await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(*) FROM platform.outbox_messages WHERE type = 'ProductChanged' AND processed_at IS NULL"));
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(*) FROM catalog.products p WHERE NOT EXISTS (SELECT 1 FROM platform.outbox_messages o " +
            "WHERE o.type = 'ProductChanged' AND o.payload->>'productId' = p.id::text)"));
    }

    [Fact]
    public async Task Black_shirts_in_size_M_are_in_stock_so_the_acceptance_query_has_results()
    {
        var count = await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(DISTINCT p.id) FROM catalog.products p " + JoinCategory("p.id") +
            " JOIN catalog.colours col ON col.product_id = p.id AND col.name = 'Black' " +
            "JOIN catalog.variants v ON v.colour_id = col.id AND v.size = 'M' " +
            "JOIN inventory.stock s ON s.variant_id = v.id AND s.on_hand > 0 WHERE cat.slug = 'shirts'");

        Assert.True(count >= 3, $"Only {count} black shirts have size M in stock.");
    }

    [Fact]
    public async Task Search_vectors_find_jeans_only_among_jeans_and_no_title_names_a_colour()
    {
        Assert.Equal(10, await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(*) FROM catalog.products WHERE search_vector @@ websearch_to_tsquery('simple', 'jeans')"));
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(*) FROM catalog.products p " + JoinCategory("p.id") +
            " WHERE p.search_vector @@ websearch_to_tsquery('simple', 'jeans') AND cat.slug <> 'jeans'"));
        Assert.Equal(0, await TestDb.ScalarAsync<long>(Cs,
            "SELECT count(*) FROM catalog.products p JOIN (SELECT DISTINCT name FROM catalog.colours) c " +
            "ON p.title ILIKE '%' || c.name || '%'"));
    }
}
