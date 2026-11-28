using System.Net;
using System.Text.Json;
using StyleStore.Api.Seeding;

namespace StyleStore.IntegrationTests;

/// <summary>Product detail and live availability. Read-only tests share the seeded API; tests that change data get their own database.</summary>
[Collection(ListingCollection.Name)]
public class CatalogDetailTests(ListingFixture fixture)
{
    private const string Base = "/api/v1/catalog";

    private static async Task<(HttpStatusCode Status, JsonElement Body)> Get(HttpClient client, string path)
    {
        var response = await client.GetAsync($"{Base}{path}");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, doc.RootElement.Clone());
    }

    private Task<string> SlugOf(string titleLike) => TestDb.ScalarAsync<string>(
        fixture.ConnectionString, "SELECT slug FROM catalog.products WHERE title ILIKE @t ORDER BY slug LIMIT 1", ("t", titleLike));

    // ---------- detail ----------

    [Fact]
    public async Task Detail_returns_the_full_static_product_page_data()
    {
        var slug = await SlugOf("%jeans%");

        var (status, p) = await Get(fixture.Client, $"/products/{slug}");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(slug, p.GetProperty("slug").GetString());
        Assert.Contains("jeans", p.GetProperty("title").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrEmpty(p.GetProperty("description").GetString()));
        Assert.False(string.IsNullOrEmpty(p.GetProperty("brand").GetProperty("name").GetString()));
        Assert.True(p.GetProperty("attributes").TryGetProperty("material", out _));
        Assert.True(p.GetProperty("attributes").TryGetProperty("fit", out _));
        Assert.Equal("jeans", p.GetProperty("categories")[0].GetProperty("slug").GetString());
        Assert.False(string.IsNullOrEmpty(p.GetProperty("modelInfo").GetString()));
        Assert.True(p.GetProperty("priceMinor").GetInt64() > 0);
    }

    [Fact]
    public async Task Detail_colours_sizes_variants_and_media_match_the_database()
    {
        var slug = await SlugOf("%oxford%");
        var productId = await TestDb.ScalarAsync<Guid>(fixture.ConnectionString, "SELECT id FROM catalog.products WHERE slug = @s", ("s", slug));

        var (_, p) = await Get(fixture.Client, $"/products/{slug}");

        var dbVariants = await TestDb.QueryAsync(fixture.ConnectionString,
            "SELECT id::text, colour_id::text, size, price_minor FROM catalog.variants WHERE product_id = @p AND is_active ORDER BY size_sort",
            r => (Id: r.GetString(0), Colour: r.GetString(1), Size: r.GetString(2), Price: r.GetInt64(3)), ("p", productId));
        var variants = p.GetProperty("variants").EnumerateArray().ToList();
        Assert.Equal(dbVariants.Select(v => v.Id).Order(), variants.Select(v => v.GetProperty("id").GetString()!).Order());
        Assert.Equal(dbVariants.Min(v => v.Price), p.GetProperty("priceMinor").GetInt64());

        // Sizes in garment order, each once.
        Assert.Equal(dbVariants.Select(v => v.Size).Distinct(), p.GetProperty("sizes").EnumerateArray().Select(s => s.GetString()!));

        // Every colour listed has a sellable variant, and every sellable colour is listed.
        var colourIds = p.GetProperty("colours").EnumerateArray().Select(c => c.GetProperty("id").GetString()!).ToList();
        Assert.Equal(dbVariants.Select(v => v.Colour).Distinct().Order(), colourIds.Order());
        Assert.All(p.GetProperty("colours").EnumerateArray(), c => Assert.Matches("^#[0-9A-Fa-f]{6}$", c.GetProperty("swatchHex").GetString()!));

        var media = p.GetProperty("media").EnumerateArray().ToList();
        Assert.NotEmpty(media);
        var dbReady = await TestDb.ScalarAsync<long>(fixture.ConnectionString,
            "SELECT count(*) FROM catalog.media WHERE product_id = @p AND status = 'ready'", ("p", productId));
        Assert.Equal(dbReady, media.Count);
        Assert.All(media, m => Assert.True(m.GetProperty("variants").TryGetProperty("card", out _)));
    }

    [Fact]
    public async Task Detail_includes_a_size_chart_with_a_row_for_every_size()
    {
        var slug = await SlugOf("%shirt%");

        var (_, p) = await Get(fixture.Client, $"/products/{slug}");

        var chart = p.GetProperty("sizeChart");
        Assert.False(string.IsNullOrEmpty(chart.GetProperty("name").GetString()));
        foreach (var size in p.GetProperty("sizes").EnumerateArray())
        {
            Assert.True(chart.GetProperty("measurements").TryGetProperty(size.GetString()!, out _), $"No chart row for {size}.");
        }
    }

    [Fact]
    public async Task Detail_slug_lookup_ignores_case()
    {
        var slug = await SlugOf("%chinos%");

        var (status, p) = await Get(fixture.Client, $"/products/{slug.ToUpperInvariant()}");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(slug, p.GetProperty("slug").GetString());
    }

    [Theory]
    [InlineData("no-such-product")]
    [InlineData("%27%3B%20DROP%20TABLE%20catalog.products%3B--")]
    public async Task Detail_for_an_unknown_slug_is_a_404_problem(string slug)
    {
        var (status, body) = await Get(fixture.Client, $"/products/{slug}");

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("NOT_FOUND", body.GetProperty("code").GetString());
        Assert.Equal(404, body.GetProperty("status").GetInt32());
        Assert.Equal(60, await TestDb.ScalarAsync<long>(fixture.ConnectionString, "SELECT count(*) FROM catalog.products"));
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("archived")]
    public async Task Products_that_are_not_active_are_hidden_everywhere(string status)
    {
        await using var api = await IsolatedApi.CreateAsync();
        var (slug, id) = (await api.Query("SELECT slug, id::text FROM catalog.products ORDER BY slug LIMIT 1", r => (r.GetString(0), r.GetString(1)))).Single();
        await api.Exec($"UPDATE catalog.products SET status = '{status}' WHERE slug = '{slug}'");

        Assert.Equal(HttpStatusCode.NotFound, (await Get(api.Client, $"/products/{slug}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Get(api.Client, $"/products/{id}/availability")).Status);
    }

    [Fact]
    public async Task Inactive_variants_and_unfinished_media_are_left_out()
    {
        await using var api = await IsolatedApi.CreateAsync();
        var slug = await api.Scalar<string>("SELECT slug FROM catalog.products ORDER BY slug LIMIT 1");
        var before = (await Get(api.Client, $"/products/{slug}")).Body;
        var variantId = before.GetProperty("variants")[0].GetProperty("id").GetString()!;
        var mediaId = before.GetProperty("media")[0].GetProperty("id").GetString()!;

        await api.Exec($"UPDATE catalog.variants SET is_active = false WHERE id = '{variantId}'");
        await api.Exec($"UPDATE catalog.media SET status = 'processing' WHERE id = '{mediaId}'");
        var after = (await Get(api.Client, $"/products/{slug}")).Body;

        Assert.DoesNotContain(after.GetProperty("variants").EnumerateArray(), v => v.GetProperty("id").GetString() == variantId);
        Assert.DoesNotContain(after.GetProperty("media").EnumerateArray(), m => m.GetProperty("id").GetString() == mediaId);
        Assert.Equal(before.GetProperty("variants").GetArrayLength() - 1, after.GetProperty("variants").GetArrayLength());
        Assert.Equal(before.GetProperty("media").GetArrayLength() - 1, after.GetProperty("media").GetArrayLength());
    }

    // ---------- availability ----------

    [Fact]
    public async Task Availability_matches_the_stock_table_for_every_variant_of_every_product()
    {
        var truth = (await TestDb.QueryAsync(fixture.ConnectionString,
            """
            SELECT v.id::text, v.product_id::text, v.colour_id::text, v.size, v.price_minor,
                   s.on_hand - s.reserved AS available, s.low_stock_threshold
              FROM catalog.variants v JOIN inventory.stock s ON s.variant_id = v.id
             WHERE v.is_active
            """,
            r => (Id: r.GetString(0), Product: r.GetString(1), Colour: r.GetString(2), Size: r.GetString(3), Price: r.GetInt64(4), Available: r.GetInt32(5), Threshold: r.GetInt32(6))))
            .ToLookup(v => v.Product);

        var seen = new HashSet<string>();
        foreach (var product in truth)
        {
            var (status, body) = await Get(fixture.Client, $"/products/{product.Key}/availability");
            Assert.Equal(HttpStatusCode.OK, status);
            var returned = body.GetProperty("variants").EnumerateArray().ToDictionary(v => v.GetProperty("variantId").GetString()!);
            Assert.Equal(product.Count(), returned.Count);

            foreach (var v in product)
            {
                var item = returned[v.Id];
                var expected = v.Available <= 0 ? "out" : v.Available <= v.Threshold ? "low" : "in_stock";
                Assert.Equal(expected, item.GetProperty("stock").GetString());
                Assert.Equal(v.Price, item.GetProperty("priceMinor").GetInt64());
                Assert.Equal(v.Colour, item.GetProperty("colourId").GetString());
                Assert.Equal(v.Size, item.GetProperty("size").GetString());
                Assert.Equal(
                    expected == "low" ? JsonValueKind.Number : JsonValueKind.Null,
                    item.GetProperty("left").ValueKind);
                seen.Add(expected);
            }
        }

        Assert.Equal(new[] { "in_stock", "low", "out" }, seen.Order()); // the seed produces all three states
    }

    [Fact]
    public async Task Availability_follows_stock_changes_immediately_and_the_low_threshold_is_inclusive()
    {
        await using var api = await IsolatedApi.CreateAsync();
        var (productId, variantId) = (await api.Query(
            "SELECT v.product_id::text, v.id::text FROM catalog.variants v ORDER BY v.id LIMIT 1", r => (r.GetString(0), r.GetString(1)))).Single();

        async Task<(string Stock, JsonElement Left)> StockWith(int onHand, int reserved, int threshold)
        {
            await api.Exec($"UPDATE inventory.stock SET on_hand = {onHand}, reserved = {reserved}, low_stock_threshold = {threshold} WHERE variant_id = '{variantId}'");
            var body = (await Get(api.Client, $"/products/{productId}/availability")).Body;
            var item = body.GetProperty("variants").EnumerateArray().Single(v => v.GetProperty("variantId").GetString() == variantId);
            return (item.GetProperty("stock").GetString()!, item.GetProperty("left"));
        }

        Assert.Equal("out", (await StockWith(0, 0, 3)).Stock);
        Assert.Equal("out", (await StockWith(5, 5, 3)).Stock); // all reserved
        var low = await StockWith(10, 7, 3); // 3 available, threshold 3: low
        Assert.Equal("low", low.Stock);
        Assert.Equal(3, low.Left.GetInt32());
        Assert.Equal("in_stock", (await StockWith(10, 6, 3)).Stock); // 4 available
        Assert.Equal("out", (await StockWith(0, 0, 0)).Stock);
        Assert.Equal("in_stock", (await StockWith(1, 0, 0)).Stock); // threshold 0 means never "low"
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000001")]
    [InlineData("not-a-guid")]
    public async Task Availability_for_an_unknown_product_is_a_404_problem(string id)
    {
        var (status, body) = await Get(fixture.Client, $"/products/{id}/availability");

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("NOT_FOUND", body.GetProperty("code").GetString());
    }

    /// <summary>A private seeded database behind its own API, for tests that change data.</summary>
    private sealed class IsolatedApi : IAsyncDisposable
    {
        private readonly TempDatabase _database;
        private readonly ApiFactory _factory;

        private IsolatedApi(TempDatabase database, ApiFactory factory)
        {
            _database = database;
            _factory = factory;
            Client = factory.CreateClient();
        }

        public HttpClient Client { get; }

        public static async Task<IsolatedApi> CreateAsync()
        {
            var database = await TempDatabase.CreateAsync();
            var code = await SeedCommand.TryRunAsync(
                ["seed", "--connection", database.ConnectionString], new StringWriter(), new StringWriter(), environmentName: "Development");
            Assert.Equal(0, code);
            return new IsolatedApi(database, new ApiFactory(database.ConnectionString));
        }

        public Task<int> Exec(string sql) => TestDb.ExecAsync(_database.ConnectionString, sql);

        public Task<T> Scalar<T>(string sql) => TestDb.ScalarAsync<T>(_database.ConnectionString, sql);

        public Task<List<T>> Query<T>(string sql, Func<Npgsql.NpgsqlDataReader, T> map) => TestDb.QueryAsync(_database.ConnectionString, sql, map);

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _factory.DisposeAsync();
            await _database.DisposeAsync();
        }
    }
}
