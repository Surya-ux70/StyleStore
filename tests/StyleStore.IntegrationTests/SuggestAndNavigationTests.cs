using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using StyleStore.Api.Seeding;

namespace StyleStore.IntegrationTests;

/// <summary>Autocomplete and the menu. Read-only tests share the seeded API; tests that change data get their own database.</summary>
[Collection(ListingCollection.Name)]
public class SuggestAndNavigationTests(ListingFixture fixture)
{
    private static async Task<(HttpStatusCode Status, JsonElement Body)> Get(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, doc.RootElement.Clone());
    }

    private async Task<JsonElement> Suggest(string q)
    {
        var (status, body) = await Get(fixture.Client, "/api/v1/search/suggest?q=" + Uri.EscapeDataString(q));
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    private static List<string> Titles(JsonElement body) =>
        body.GetProperty("products").EnumerateArray().Select(p => p.GetProperty("title").GetString()!).ToList();

    // ---------- suggest ----------

    [Fact]
    public async Task Typing_the_start_of_a_word_suggests_up_to_eight_products_and_matching_categories()
    {
        var body = await Suggest("jea");

        var titles = Titles(body);
        Assert.Equal(8, titles.Count); // ten jeans exist, the list is capped
        Assert.All(titles, t => Assert.Contains("jeans", t, StringComparison.OrdinalIgnoreCase));
        var category = body.GetProperty("categories").EnumerateArray().Single();
        Assert.Equal("jeans", category.GetProperty("slug").GetString());
        Assert.Equal("Jeans", category.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Suggestions_ignore_case_and_extra_spaces()
    {
        var a = Titles(await Suggest("jea"));
        var b = Titles(await Suggest("  JEA  "));

        Assert.Equal(a, b);
    }

    [Fact]
    public async Task A_word_in_the_middle_of_a_title_counts_and_a_partial_word_inside_another_does_not()
    {
        var fit = Titles(await Suggest("fit"));
        Assert.NotEmpty(fit);
        Assert.All(fit, t => Assert.Matches(new Regex(@"(^|[^a-z0-9])fit", RegexOptions.IgnoreCase), t));

        // "ine" appears inside words such as "Linen" and "Pinstripe"; only words that start with it may match.
        var inside = Titles(await Suggest("ine"));
        Assert.All(inside, t => Assert.Matches(new Regex(@"(^|[^a-z0-9])ine", RegexOptions.IgnoreCase), t));
    }

    [Fact]
    public async Task Titles_that_start_with_the_text_come_before_titles_that_merely_contain_a_word_starting_with_it()
    {
        var titles = Titles(await Suggest("slim"));

        Assert.True(titles.Count > 1);
        var startsWith = titles.Select(t => t.StartsWith("slim", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(startsWith.OrderByDescending(x => x), startsWith); // all the true ones first
    }

    [Fact]
    public async Task Several_words_match_as_a_phrase()
    {
        var titles = Titles(await Suggest("slim fi"));

        Assert.NotEmpty(titles);
        Assert.All(titles, t => Assert.Contains("slim fit", t, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Each_suggested_product_carries_what_the_dropdown_needs()
    {
        var product = (await Suggest("jea")).GetProperty("products")[0];

        Assert.NotEqual(Guid.Empty, product.GetProperty("id").GetGuid());
        Assert.False(string.IsNullOrEmpty(product.GetProperty("slug").GetString()));
        Assert.True(product.GetProperty("priceMinor").GetInt64() > 0);
        Assert.False(string.IsNullOrEmpty(product.GetProperty("image").GetProperty("key").GetString()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("j")]
    [InlineData(" j ")]
    [InlineData("zzzzqq")]
    public async Task Too_short_or_unmatched_text_gives_empty_lists_not_an_error(string q)
    {
        var body = await Suggest(q);

        Assert.Empty(body.GetProperty("products").EnumerateArray());
        Assert.Empty(body.GetProperty("categories").EnumerateArray());
    }

    [Fact]
    public async Task A_missing_q_gives_empty_lists()
    {
        var (status, body) = await Get(fixture.Client, "/api/v1/search/suggest");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(body.GetProperty("products").EnumerateArray());
    }

    [Theory]
    [InlineData(".*")]
    [InlineData("%%")]
    [InlineData("(")]
    [InlineData("[a-")]
    [InlineData("\\")]
    [InlineData("'; DROP TABLE catalog.products; --")]
    [InlineData("^^$$")]
    public async Task Regular_expression_and_sql_characters_are_just_text(string q)
    {
        var body = await Suggest(q);

        Assert.Empty(body.GetProperty("products").EnumerateArray());
        Assert.Equal(60, await TestDb.ScalarAsync<long>(fixture.ConnectionString, "SELECT count(*) FROM catalog.products"));
    }

    [Fact]
    public async Task Very_long_text_is_cut_not_rejected()
    {
        var (status, _) = await Get(fixture.Client, "/api/v1/search/suggest?q=" + new string('a', 5000));

        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task Draft_products_and_empty_categories_are_not_suggested()
    {
        await using var api = await IsolatedApi.CreateAsync();
        await api.Exec("UPDATE catalog.products SET status = 'draft' WHERE title ILIKE '%jeans%'");

        var body = (await Get(api.Client, "/api/v1/search/suggest?q=jea")).Body;

        Assert.Empty(body.GetProperty("products").EnumerateArray());
        Assert.Empty(body.GetProperty("categories").EnumerateArray()); // the jeans category now has no active product
    }

    // ---------- navigation ----------

    [Fact]
    public async Task Navigation_lists_the_categories_then_the_collections_and_an_empty_offer_strip()
    {
        var (status, body) = await Get(fixture.Client, "/api/v1/content/navigation");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(body.GetProperty("offers").EnumerateArray());
        var menu = body.GetProperty("menu").EnumerateArray().ToList();
        var types = menu.Select(m => m.GetProperty("type").GetString()).ToList();
        Assert.Equal(6, types.Count(t => t == "category"));
        Assert.Equal(3, types.Count(t => t == "collection"));
        Assert.Equal(types.OrderBy(t => t == "collection"), types); // categories come first

        Assert.All(menu, m =>
        {
            Assert.Equal("/collections/" + m.GetProperty("slug").GetString(), m.GetProperty("href").GetString());
            Assert.False(string.IsNullOrEmpty(m.GetProperty("name").GetString()));
        });
        Assert.Equal("shirts", menu[0].GetProperty("slug").GetString()); // the seed's category order is kept
    }

    [Fact]
    public async Task Navigation_nests_sub_categories_and_keeps_a_parent_whose_products_are_all_below_it()
    {
        await using var api = await IsolatedApi.CreateAsync();
        await api.Exec(
            """
            INSERT INTO catalog.categories (id, parent_id, slug, name, sort_order) VALUES
              ('00000000-0000-0000-0000-0000000000a1', NULL, 'accessories', 'Accessories', 50),
              ('00000000-0000-0000-0000-0000000000a2', '00000000-0000-0000-0000-0000000000a1', 'belts', 'Belts', 1),
              ('00000000-0000-0000-0000-0000000000a3', '00000000-0000-0000-0000-0000000000a1', 'ties', 'Ties', 2);
            INSERT INTO catalog.product_categories (product_id, category_id)
              SELECT id, '00000000-0000-0000-0000-0000000000a2' FROM catalog.products LIMIT 1;
            """);

        var menu = (await Get(api.Client, "/api/v1/content/navigation")).Body.GetProperty("menu");

        var accessories = menu.EnumerateArray().Single(m => m.GetProperty("slug").GetString() == "accessories");
        var children = accessories.GetProperty("children").EnumerateArray().Select(c => c.GetProperty("slug").GetString()).ToList();
        Assert.Equal(new[] { "belts" }, children); // "ties" has no products, so it is left out
    }

    [Fact]
    public async Task Navigation_leaves_out_empty_categories_and_empty_collections()
    {
        await using var api = await IsolatedApi.CreateAsync();
        await api.Exec("UPDATE catalog.products SET status = 'archived' WHERE id IN (SELECT pc.product_id FROM catalog.product_categories pc JOIN catalog.categories c ON c.id = pc.category_id WHERE c.slug = 'shoes')");
        await api.Exec("INSERT INTO catalog.collections (id, slug, title) VALUES (gen_random_uuid(), 'empty-one', 'Empty One')");

        var slugs = (await Get(api.Client, "/api/v1/content/navigation")).Body.GetProperty("menu")
            .EnumerateArray().Select(m => m.GetProperty("slug").GetString()).ToList();

        Assert.DoesNotContain("shoes", slugs);
        Assert.DoesNotContain("empty-one", slugs);
        Assert.Contains("shirts", slugs);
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

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _factory.DisposeAsync();
            await _database.DisposeAsync();
        }
    }
}
