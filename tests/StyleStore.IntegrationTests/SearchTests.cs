using Npgsql;
using StyleStore.Api.Seeding;
using StyleStore.Catalog.Infrastructure;

namespace StyleStore.IntegrationTests;

/// <summary>Search against the seeded catalog (read-only tests share one database).</summary>
[Collection(SeededCollection.Name)]
public class SearchTests(SeededDatabaseFixture fixture)
{
    private async Task<IReadOnlyList<SearchHit>> Search(string? q, int limit = 24)
    {
        await using var dataSource = NpgsqlDataSource.Create(fixture.ConnectionString);
        return await new ProductSearch(dataSource).FindAsync(q, limit);
    }

    [Theory]
    [InlineData("  Slim   JEANS ", new[] { "slim", "jeans" })]
    [InlineData("\"slim\" -denim or shirt", new[] { "slim", "denim", "shirt" })]
    [InlineData("T-Shirt levi's", new[] { "t-shirt", "levi's" })]
    [InlineData("jeans jeans", new[] { "jeans" })]
    [InlineData("", new string[0])]
    [InlineData("   ", new string[0])]
    [InlineData("!!! ???", new string[0])]
    public void Parse_gives_plain_lower_case_words(string query, string[] expected)
    {
        Assert.Equal(expected, SearchTerms.Parse(query));
    }

    [Fact]
    public void Parse_caps_the_number_and_length_of_words()
    {
        Assert.Equal(SearchTerms.MaxWords, SearchTerms.Parse("a1 b2 c3 d4 e5 f6 g7 h8 i9 j10 k11").Count);
        Assert.True(SearchTerms.Parse(new string('x', 5000)).Single().Length <= SearchTerms.MaxLength);
    }

    [Fact]
    public async Task Jeans_finds_exactly_the_jeans_and_none_of_them_are_fuzzy()
    {
        var hits = await Search("jeans");

        Assert.Equal(10, hits.Count);
        Assert.All(hits, h => Assert.Contains("jeans", h.Title, StringComparison.OrdinalIgnoreCase));
        Assert.All(hits, h => Assert.False(h.Fuzzy));
    }

    [Fact]
    public async Task Jens_still_finds_jeans_through_the_typo_fallback()
    {
        var hits = await Search("jens");

        Assert.NotEmpty(hits);
        Assert.All(hits, h => Assert.Contains("jeans", h.Title, StringComparison.OrdinalIgnoreCase));
        Assert.All(hits, h => Assert.True(h.Fuzzy));
    }

    [Fact]
    public async Task Denim_finds_the_same_products_as_jeans_because_they_are_synonyms()
    {
        var jeans = (await Search("jeans")).Select(h => h.Id).Order().ToList();
        var denim = (await Search("denim")).Select(h => h.Id).Order().ToList();

        Assert.Equal(jeans, denim);
    }

    [Fact]
    public async Task Tee_finds_t_shirts_and_the_synonym_works_when_the_word_is_the_expansion_too()
    {
        var tee = await Search("tee");

        Assert.NotEmpty(tee);
        Assert.All(tee, h => Assert.Contains("t-shirt", h.Title, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(tee.Select(h => h.Id).Order(), (await Search("t-shirt")).Select(h => h.Id).Order());
    }

    [Fact]
    public async Task Every_word_is_required_and_a_synonym_can_stand_in_for_each_word()
    {
        var hits = await Search("slim denim");

        // Only two products have both words; fewer than 5 means near-misses follow, but always after them.
        var exact = hits.TakeWhile(h => !h.Fuzzy).ToList();
        Assert.Equal(2, exact.Count);
        Assert.All(exact, h =>
        {
            Assert.Contains("slim", h.Title, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("jeans", h.Title, StringComparison.OrdinalIgnoreCase);
        });
        Assert.All(hits.Skip(exact.Count), h => Assert.True(h.Fuzzy));
    }

    [Fact]
    public async Task Case_and_spacing_do_not_matter()
    {
        Assert.Equal(
            (await Search("jeans")).Select(h => h.Id),
            (await Search("   JEANS  ")).Select(h => h.Id));
    }

    [Fact]
    public async Task Nonsense_and_empty_queries_return_nothing()
    {
        Assert.Empty(await Search("zzzqqqxxx"));
        Assert.Empty(await Search(""));
        Assert.Empty(await Search(null));
        Assert.Empty(await Search("!!!"));
    }

    [Fact]
    public async Task The_limit_is_respected()
    {
        Assert.Equal(3, (await Search("jeans", limit: 3)).Count);
    }

    [Fact]
    public async Task Search_input_is_never_treated_as_sql()
    {
        var hits = await Search("'; DROP TABLE catalog.products; --");

        Assert.Empty(hits);
        Assert.Equal(60, await TestDb.ScalarAsync<long>(fixture.ConnectionString, "SELECT count(*) FROM catalog.products"));
    }

    [Fact]
    public async Task Draft_and_archived_products_are_not_found()
    {
        await using var database = await TempDatabase.CreateAsync();
        await SeedCommand.TryRunAsync(["seed", "--connection", database.ConnectionString], new StringWriter(), new StringWriter(), environmentName: "Development");
        await TestDb.ExecAsync(database.ConnectionString,
            "UPDATE catalog.products SET status = 'draft' WHERE slug IN (SELECT slug FROM catalog.products WHERE title ILIKE '%jeans%' ORDER BY slug LIMIT 1)");
        await TestDb.ExecAsync(database.ConnectionString,
            "UPDATE catalog.products SET status = 'archived' WHERE slug IN (SELECT slug FROM catalog.products WHERE title ILIKE '%jeans%' AND status = 'active' ORDER BY slug LIMIT 1)");

        await using var dataSource = NpgsqlDataSource.Create(database.ConnectionString);
        var hits = await new ProductSearch(dataSource).FindAsync("jeans");

        Assert.Equal(8, hits.Count);
    }

    [Theory]
    [InlineData("INSERT INTO catalog.search_synonyms (term, synonym) VALUES ('Shirt', 'top')")] // upper case
    [InlineData("INSERT INTO catalog.search_synonyms (term, synonym) VALUES ('top', 'top')")] // same word
    [InlineData("INSERT INTO catalog.search_synonyms (term, synonym) VALUES ('jeans', 'denim')")] // duplicate
    public async Task The_synonym_table_rejects_bad_rows(string sql)
    {
        await Assert.ThrowsAsync<PostgresException>(() => TestDb.ExecAsync(fixture.ConnectionString, sql));
    }
}
