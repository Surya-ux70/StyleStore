using System.Net;
using System.Text.Json;

namespace StyleStore.IntegrationTests;

/// <summary>GET /api/v1/catalog/listings/{slug}: the title, breadcrumb and subcategory chips above a listing grid.</summary>
[Collection(ListingCollection.Name)]
public class ListingInfoTests(ListingFixture fixture)
{
    private static async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> Get(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, doc.RootElement.Clone(), response);
    }

    private static List<string?> Slugs(JsonElement list) => [.. list.EnumerateArray().Select(l => l.GetProperty("slug").GetString())];

    [Fact]
    public async Task A_top_level_category_has_its_title_and_no_breadcrumb()
    {
        var (status, body, _) = await Get(fixture.Client, "/api/v1/catalog/listings/shirts");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("category", body.GetProperty("kind").GetString());
        Assert.Equal("shirts", body.GetProperty("slug").GetString());
        Assert.Equal("Shirts", body.GetProperty("title").GetString());
        Assert.Empty(body.GetProperty("breadcrumb").EnumerateArray());
        Assert.Empty(body.GetProperty("children").EnumerateArray());
    }

    [Fact]
    public async Task A_collection_is_found_by_its_slug_whatever_the_case()
    {
        var (status, body, _) = await Get(fixture.Client, "/api/v1/catalog/listings/Bestsellers");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("collection", body.GetProperty("kind").GetString());
        Assert.Equal("bestsellers", body.GetProperty("slug").GetString());
        Assert.Equal("Bestsellers", body.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("imageKey").ValueKind);
    }

    [Theory]
    [InlineData("no-such-listing")]
    [InlineData("a-very-long-slug-that-goes-on-and-on-past-the-eighty-character-limit-for-any-slug-at-all")]
    public async Task An_unknown_slug_is_404_with_a_problem(string slug)
    {
        var (status, body, _) = await Get(fixture.Client, "/api/v1/catalog/listings/" + slug);

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("NOT_FOUND", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_sub_category_has_its_parents_top_first_and_a_parent_lists_only_children_with_products()
    {
        await using var api = await SeededApi.CreateAsync();
        await api.Exec(
            """
            INSERT INTO catalog.categories (id, parent_id, slug, name, sort_order, image_key) VALUES
              ('00000000-0000-0000-0000-0000000000a1', NULL, 'accessories', 'Accessories', 50, 'categories/accessories.jpg'),
              ('00000000-0000-0000-0000-0000000000a2', '00000000-0000-0000-0000-0000000000a1', 'leather', 'Leather', 2, NULL),
              ('00000000-0000-0000-0000-0000000000a3', '00000000-0000-0000-0000-0000000000a2', 'belts', 'Belts', 1, NULL),
              ('00000000-0000-0000-0000-0000000000a4', '00000000-0000-0000-0000-0000000000a1', 'ties', 'Ties', 1, NULL),
              ('00000000-0000-0000-0000-0000000000a5', '00000000-0000-0000-0000-0000000000a1', 'caps', 'Caps', 3, NULL);
            INSERT INTO catalog.product_categories (product_id, category_id)
              SELECT id, '00000000-0000-0000-0000-0000000000a3' FROM catalog.products WHERE status = 'active' LIMIT 1;
            INSERT INTO catalog.product_categories (product_id, category_id)
              SELECT id, '00000000-0000-0000-0000-0000000000a5' FROM catalog.products WHERE status = 'active' OFFSET 1 LIMIT 1;
            """);

        var belts = (await Get(api.Client, "/api/v1/catalog/listings/belts")).Body;
        Assert.Equal(new[] { "accessories", "leather" }, Slugs(belts.GetProperty("breadcrumb")));
        var top = belts.GetProperty("breadcrumb")[0];
        Assert.Equal("Accessories", top.GetProperty("title").GetString());
        Assert.Equal("/collections/accessories", top.GetProperty("href").GetString());

        var accessories = (await Get(api.Client, "/api/v1/catalog/listings/accessories")).Body;
        Assert.Equal("categories/accessories.jpg", accessories.GetProperty("imageKey").GetString());
        // "leather" has products only below it (in belts) and stays; "ties" has none and is left out; sort order is kept.
        Assert.Equal(new[] { "leather", "caps" }, Slugs(accessories.GetProperty("children")));
        Assert.Equal("/collections/caps", accessories.GetProperty("children")[1].GetProperty("href").GetString());

        // A category with no products is still a listing (the page shows "nothing here yet" rather than a 404).
        Assert.Equal(HttpStatusCode.OK, (await Get(api.Client, "/api/v1/catalog/listings/ties")).Status);
    }

    [Fact]
    public async Task A_cycle_in_bad_data_does_not_hang_the_breadcrumb()
    {
        await using var api = await SeededApi.CreateAsync();
        await api.Exec(
            """
            INSERT INTO catalog.categories (id, parent_id, slug, name, sort_order) VALUES
              ('00000000-0000-0000-0000-0000000000b1', NULL, 'loop-a', 'Loop A', 60),
              ('00000000-0000-0000-0000-0000000000b2', '00000000-0000-0000-0000-0000000000b1', 'loop-b', 'Loop B', 61);
            UPDATE catalog.categories SET parent_id = '00000000-0000-0000-0000-0000000000b2' WHERE slug = 'loop-a';
            """);

        var (status, body, _) = await Get(api.Client, "/api/v1/catalog/listings/loop-b");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body.GetProperty("breadcrumb").GetArrayLength() <= 6);
    }

    [Fact]
    public async Task When_a_category_and_a_collection_share_a_slug_the_category_wins()
    {
        await using var api = await SeededApi.CreateAsync();
        await api.Exec("INSERT INTO catalog.collections (id, slug, title) VALUES (gen_random_uuid(), 'shirts', 'Shirt Edit')");

        var body = (await Get(api.Client, "/api/v1/catalog/listings/shirts")).Body;

        Assert.Equal("category", body.GetProperty("kind").GetString());
        Assert.Equal("Shirts", body.GetProperty("title").GetString());
    }
}
