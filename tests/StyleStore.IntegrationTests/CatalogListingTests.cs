using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Api.Seeding;
using StyleStore.Platform;
using StyleStore.Platform.Outbox;

namespace StyleStore.IntegrationTests;

/// <summary>A seeded database whose outbox has been dispatched (so the facets exist), served by the real API.</summary>
public sealed class ListingFixture : IAsyncLifetime
{
    private TempDatabase? _database;
    private ApiFactory? _factory;

    public string ConnectionString => _database!.ConnectionString;

    public HttpClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        _database = await TempDatabase.CreateAsync();
        var code = await SeedCommand.TryRunAsync(
            ["seed", "--connection", _database.ConnectionString], new StringWriter(), new StringWriter(), environmentName: "Development");
        Assert.Equal(0, code);

        _factory = new ApiFactory(_database.ConnectionString);
        var withDispatcher = _factory.WithWebHostBuilder(b =>
        {
            // The tests send far more than 120 requests a minute from one address.
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?> { ["RateLimit:PermitPerMinute"] = "100000" }));
            b.ConfigureServices(s => s.AddOutboxDispatcher());
        });
        await withDispatcher.Services.GetRequiredService<OutboxDispatcher>().DrainAsync(default);
        Client = withDispatcher.CreateClient();
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class ListingCollection : ICollectionFixture<ListingFixture>
{
    public const string Name = "listing";
}

[Collection(ListingCollection.Name)]
public class CatalogListingTests(ListingFixture fixture)
{
    private const string Base = "/api/v1/catalog";

    private sealed record Page(List<JsonElement> Items, string? NextCursor, long Total)
    {
        public List<string> Ids => Items.Select(i => i.GetProperty("id").GetString()!).ToList();

        public List<long> Prices => Items.Select(i => i.GetProperty("priceMinor").GetInt64()).ToList();
    }

    private async Task<Page> GetPage(string query)
    {
        var response = await fixture.Client.GetAsync($"{Base}/products?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        return new Page(
            root.GetProperty("items").EnumerateArray().Select(e => e.Clone()).ToList(),
            root.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : root.GetProperty("nextCursor").GetString(),
            root.GetProperty("total").GetInt64());
    }

    private async Task<Dictionary<string, Dictionary<string, long>>> GetFacets(string query)
    {
        var response = await fixture.Client.GetAsync($"{Base}/facets?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("facets").EnumerateArray().ToDictionary(
            f => f.GetProperty("key").GetString()!,
            f => f.GetProperty("values").EnumerateArray().ToDictionary(v => v.GetProperty("value").GetString()!, v => v.GetProperty("count").GetInt64()));
    }

    /// <summary>All ids by following nextCursor until it is null.</summary>
    private async Task<List<string>> Walk(string query, int limit)
    {
        var ids = new List<string>();
        string? cursor = null;
        for (var guard = 0; guard < 100; guard++)
        {
            var page = await GetPage($"{query}&limit={limit}" + (cursor is null ? "" : $"&cursor={cursor}"));
            ids.AddRange(page.Ids);
            if (page.NextCursor is null)
            {
                return ids;
            }

            cursor = page.NextCursor;
        }

        throw new InvalidOperationException("Pagination did not finish.");
    }

    // ---------- the M1 acceptance query ----------

    [Fact]
    public async Task Acceptance_black_shirts_in_size_M_cheapest_first_in_under_100_ms()
    {
        const string query = "category=shirts&size=M&colour=black&sort=price_asc";

        var page = await GetPage(query);

        // Independent truth straight from variants and stock (not from the facet table).
        var expected = await TestDb.QueryAsync(fixture.ConnectionString,
            """
            SELECT p.id::text, min(v.price_minor) AS price
              FROM catalog.products p
              JOIN catalog.variants v ON v.product_id = p.id AND v.is_active
              JOIN catalog.colours c ON c.id = v.colour_id
              JOIN inventory.stock s ON s.variant_id = v.id
             WHERE p.status = 'active' AND s.on_hand - s.reserved > 0 AND v.size = 'M' AND lower(c.name) = 'black'
               AND p.id IN (SELECT pc.product_id FROM catalog.product_categories pc JOIN catalog.categories ca ON ca.id = pc.category_id WHERE ca.slug = 'shirts')
             GROUP BY p.id
             ORDER BY price, p.id
            """, r => (Id: r.GetString(0), Price: r.GetInt64(1)));

        Assert.True(expected.Count >= 5, "The seed guarantees black shirts in size M.");
        Assert.Equal(expected.Select(e => e.Id), page.Ids);
        Assert.Equal(expected.Select(e => e.Price), page.Prices);
        Assert.Equal(expected.Count, page.Total);

        var best = TimeSpan.MaxValue;
        for (var i = 0; i < 5; i++)
        {
            var watch = Stopwatch.StartNew();
            await GetPage(query);
            best = watch.Elapsed < best ? watch.Elapsed : best;
        }

        Assert.True(best < TimeSpan.FromMilliseconds(100), $"Fastest of 5 runs took {best.TotalMilliseconds:F0} ms.");
    }

    // ---------- results match what is really in stock ----------

    [Theory]
    [InlineData("", "", "")]
    [InlineData("size=M", "", "AND v.size = 'M'")]
    [InlineData("size=M&size=L", "", "AND v.size IN ('M','L')")]
    [InlineData("size[]=M&size[]=L", "", "AND v.size IN ('M','L')")]
    [InlineData("size=m,l", "", "AND v.size IN ('M','L')")]
    [InlineData("colour=black", "", "AND lower(c.name) = 'black'")]
    [InlineData("colour=Navy&size=32", "", "AND lower(c.name) = 'navy' AND v.size = '32'")]
    [InlineData("priceMin=100000&priceMax=200000", "", "AND v.price_minor BETWEEN 100000 AND 200000")]
    [InlineData("priceMax=150000&size=L", "", "AND v.price_minor <= 150000 AND v.size = 'L'")]
    [InlineData("category=jeans", "AND lower(p.title) LIKE '%jeans%'", "")]
    [InlineData("category=nonexistent", "AND false", "")]
    public async Task Listing_returns_exactly_the_active_products_with_a_matching_in_stock_variant(string query, string productWhere, string variantWhere)
    {
        var expected = await TestDb.QueryAsync(fixture.ConnectionString,
            $"""
            SELECT p.id::text FROM catalog.products p
             WHERE p.status = 'active' {productWhere}
               AND EXISTS (SELECT 1 FROM catalog.variants v
                             JOIN catalog.colours c ON c.id = v.colour_id
                             JOIN inventory.stock s ON s.variant_id = v.id
                            WHERE v.product_id = p.id AND v.is_active AND s.on_hand - s.reserved > 0 {variantWhere})
            """, r => r.GetString(0));

        var all = await Walk(query, 60);

        Assert.Equal(expected.Order().ToList(), all.Order().ToList());
        Assert.Equal(expected.Count, (await GetPage(query + "&limit=1")).Total);
    }

    [Fact]
    public async Task A_collection_filter_keeps_only_that_collections_products()
    {
        var slug = await TestDb.ScalarAsync<string>(fixture.ConnectionString, "SELECT slug FROM catalog.collections ORDER BY slug LIMIT 1");
        var members = await TestDb.QueryAsync(fixture.ConnectionString,
            "SELECT cp.product_id::text FROM catalog.collection_products cp JOIN catalog.collections c ON c.id = cp.collection_id WHERE c.slug = @s",
            r => r.GetString(0), ("s", slug));

        var ids = await Walk($"collection={slug}", 60);

        Assert.NotEmpty(ids);
        Assert.All(ids, id => Assert.Contains(id, members));
    }

    // ---------- sorting and cursor pagination ----------

    [Theory]
    [InlineData("newest")]
    [InlineData("price_asc")]
    [InlineData("price_desc")]
    [InlineData("popular")]
    public async Task Paging_through_every_page_gives_the_same_list_as_one_big_page_with_no_repeats(string sort)
    {
        var onePage = (await GetPage($"sort={sort}&limit=60")).Ids;
        var paged = await Walk($"sort={sort}", 7);

        Assert.Equal(onePage, paged);
        Assert.Equal(paged.Count, paged.Distinct().Count());
        Assert.True(paged.Count > 40);
    }

    [Fact]
    public async Task Price_sorts_are_ordered_and_popular_follows_sales()
    {
        var asc = (await GetPage("sort=price_asc&limit=60")).Prices;
        var desc = (await GetPage("sort=price_desc&limit=60")).Prices;
        Assert.Equal(asc.Order(), asc);
        Assert.Equal(desc.OrderDescending(), desc);

        var popular = await GetPage("sort=popular&limit=60");
        var sales = await TestDb.QueryAsync(fixture.ConnectionString, "SELECT id::text, sales_count FROM catalog.products", r => (r.GetString(0), r.GetInt32(1)));
        var salesById = sales.ToDictionary(s => s.Item1, s => s.Item2);
        var sequence = popular.Ids.Select(id => salesById[id]).ToList();
        Assert.Equal(sequence.OrderDescending(), sequence);
    }

    [Fact]
    public async Task Newest_puts_the_most_recently_published_first()
    {
        var ids = (await GetPage("sort=newest&limit=60")).Ids;
        var published = await TestDb.QueryAsync(fixture.ConnectionString, "SELECT id::text, published_at FROM catalog.products", r => (r.GetString(0), r.GetFieldValue<DateTime>(1)));
        var byId = published.ToDictionary(p => p.Item1, p => p.Item2);
        var times = ids.Select(id => byId[id]).ToList();
        Assert.Equal(times.OrderDescending(), times);
    }

    [Fact]
    public async Task Default_page_size_is_24_and_the_limit_is_capped_at_60()
    {
        var first = await GetPage("");
        Assert.Equal(24, first.Items.Count);
        Assert.NotNull(first.NextCursor);

        var big = await GetPage("limit=1000");
        Assert.Equal(60, big.Items.Count);
        Assert.Null(big.NextCursor);
        Assert.Equal(big.Total, big.Items.Count);
    }

    [Fact]
    public async Task Cards_carry_price_image_and_colours()
    {
        var page = await GetPage("limit=5");

        Assert.All(page.Items, card =>
        {
            Assert.True(card.GetProperty("priceMinor").GetInt64() > 0);
            Assert.False(string.IsNullOrEmpty(card.GetProperty("slug").GetString()));
            Assert.False(string.IsNullOrEmpty(card.GetProperty("image").GetProperty("key").GetString()));
            Assert.True(card.GetProperty("image").GetProperty("variants").TryGetProperty("card", out _));
            Assert.NotEmpty(card.GetProperty("colours").EnumerateArray());
        });
    }

    // ---------- search inside the listing ----------

    [Fact]
    public async Task A_search_query_narrows_the_listing_and_finds_jeans_despite_a_typo()
    {
        var jeans = await GetPage("q=jeans&limit=60");
        var typo = await GetPage("q=jens&limit=60");

        Assert.True(jeans.Total > 0);
        Assert.All(jeans.Items, c => Assert.Contains("jeans", c.GetProperty("title").GetString(), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(jeans.Ids.Order(), typo.Ids.Order());

        var cheapestFirst = await GetPage("q=jeans&sort=price_asc&limit=60");
        Assert.Equal(cheapestFirst.Prices.Order(), cheapestFirst.Prices);
        Assert.Equal((await Walk("q=jeans&sort=relevance", 3)).Count, jeans.Total);
    }

    // ---------- facets ----------

    [Theory]
    [InlineData("")]
    [InlineData("category=shirts")]
    [InlineData("category=shirts&size=M&colour=black")]
    [InlineData("category=jeans&size=32")]
    [InlineData("colour=navy&priceMax=250000")]
    [InlineData("size=L&size=M")]
    [InlineData("q=jeans")]
    public async Task Facet_counts_equal_the_listing_total_you_get_by_picking_that_value(string query)
    {
        var facets = await GetFacets(query);
        Assert.Equal(new[] { "colour", "fit", "size" }, facets.Keys.Order());

        var checkedAny = 0;
        foreach (var (key, values) in facets)
        {
            // The same filters, but with this facet's own selection replaced by the single value.
            var others = string.Join('&', query.Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Where(part => !(part.StartsWith(key + "=", StringComparison.Ordinal) || part.StartsWith(key + "[]=", StringComparison.Ordinal))));
            foreach (var (value, count) in values)
            {
                var total = (await GetPage($"{others}&{key}={Uri.EscapeDataString(value)}&limit=1")).Total;
                Assert.True(count == total, $"{key}={value} under '{query}': facet says {count}, listing says {total}.");
                checkedAny++;
            }
        }

        Assert.True(checkedAny > 0, "Expected at least one facet value to compare.");
    }

    [Fact]
    public async Task Facets_list_every_size_colour_and_fit_that_has_stock()
    {
        var facets = await GetFacets("category=shirts");

        Assert.Contains("M", facets["size"].Keys);
        Assert.True(facets["colour"].ContainsKey("black"));
        Assert.All(facets.Values.SelectMany(v => v.Values), count => Assert.True(count > 0));
        Assert.True(facets["size"]["M"] <= 10, "Only 10 shirts exist, so no facet can count more.");
    }

    // ---------- bad input ----------

    [Theory]
    [InlineData("sort=cheapest", "sort")]
    [InlineData("sort=relevance", "sort")]
    [InlineData("limit=0", "limit")]
    [InlineData("limit=abc", "limit")]
    [InlineData("limit=-5", "limit")]
    [InlineData("priceMin=abc", "priceMin")]
    [InlineData("priceMax=-1", "priceMax")]
    [InlineData("priceMin=500&priceMax=100", "priceMin")]
    [InlineData("cursor=not-a-cursor", "cursor")]
    public async Task Bad_input_gets_a_400_problem_with_a_stable_code(string query, string field)
    {
        var response = await fixture.Client.GetAsync($"{Base}/products?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("VALIDATION_FAILED", doc.RootElement.GetProperty("code").GetString());
        Assert.Equal(400, doc.RootElement.GetProperty("status").GetInt32());
        Assert.True(doc.RootElement.GetProperty("errors").TryGetProperty(field, out _));
    }

    [Fact]
    public async Task A_cursor_from_one_sort_cannot_be_used_with_another()
    {
        var cursor = (await GetPage("sort=price_asc&limit=5")).NextCursor;

        var response = await fixture.Client.GetAsync($"{Base}/products?sort=newest&cursor={cursor}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("Newest", "not-a-time")]
    [InlineData("PriceAsc", "12abc")]
    public async Task A_hand_made_cursor_with_an_unreadable_key_is_a_400_not_a_crash(string sort, string key)
    {
        var json = $$"""{"S":"{{sort}}","K":"{{key}}","I":"{{Guid.NewGuid()}}"}""";
        var cursor = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var sortParam = sort == "Newest" ? "newest" : "price_asc";

        var response = await fixture.Client.GetAsync($"{Base}/products?sort={sortParam}&cursor={cursor}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Facets_reject_bad_filters_too()
    {
        var response = await fixture.Client.GetAsync($"{Base}/facets?priceMin=oops");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Hostile_filter_values_are_just_values()
    {
        var page = await GetPage("category=" + Uri.EscapeDataString("x'; DROP TABLE catalog.products;--") + "&size=" + Uri.EscapeDataString("M' OR '1'='1"));

        Assert.Empty(page.Items);
        Assert.Equal(60, await TestDb.ScalarAsync<long>(fixture.ConnectionString, "SELECT count(*) FROM catalog.products"));
    }
}
