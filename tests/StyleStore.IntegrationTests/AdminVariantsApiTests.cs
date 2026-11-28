using System.Net;
using System.Text.Json;
using StyleStore.Identity.Domain;

namespace StyleStore.IntegrationTests;

/// <summary>Colours and the colour × size matrix: SKUs, prices, stock through Inventory, deactivation, validation and roles.</summary>
[Collection(PostgresCollection.Name)]
public class AdminVariantsApiTests(PostgresFixture db)
{
    private const string Products = "/api/v1/admin/products";
    private static readonly string[] Sizes = ["S", "M", "L", "XL", "XXL"];

    private async Task<Browser> SignedIn(AuthApi api, AdminRole role = AdminRole.Merchandiser)
    {
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, role);
        var browser = api.NewBrowser();
        await browser.SignInAdminAsync(admin, api.Clock);
        return browser;
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        Assert.True(response.StatusCode == status, $"expected {(int)status}, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await Browser.ReadAsync(response);
    }

    private static async Task<JsonElement> Errors(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"expected 400, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await Browser.ReadAsync(response)).GetProperty("errors");
    }

    /// <summary>"Oxford Shirt" with Navy and White, as in the M3 acceptance check.</summary>
    private static async Task<(string Id, Guid Navy, Guid White)> OxfordAsync(Browser browser)
    {
        var product = await Ok(await browser.PostAsync(Products, new { title = $"Oxford Shirt {Guid.NewGuid():N}", productType = "shirt", attributes = new { fit = "Regular", material = "Oxford cotton" } }), HttpStatusCode.Created);
        var id = product.GetProperty("id").GetString()!;
        await Ok(await browser.PostAsync($"{Products}/{id}/colours", new { name = "Navy", swatchHex = "#1f2a44" }), HttpStatusCode.Created);
        var withBoth = await Ok(await browser.PostAsync($"{Products}/{id}/colours", new { name = "White", swatchHex = "#F5F5F5" }), HttpStatusCode.Created);
        var colours = withBoth.GetProperty("colours").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!, c => c.GetProperty("id").GetGuid());
        return (id, colours["Navy"], colours["White"]);
    }

    private static object[] Matrix(Guid navy, Guid white, long price = 129900, int onHand = 5, string[]? sizes = null) =>
        [.. new[] { navy, white }.SelectMany(colour => (sizes ?? Sizes).Select(size => new { colourId = colour, size, priceMinor = price, onHand }))];

    [Fact]
    public async Task Colours_are_added_in_order_with_tidy_swatches_and_names_must_be_unique()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (id, navy, _) = await OxfordAsync(browser);

        var product = await Ok(await browser.GetAsync($"{Products}/{id}"));
        Assert.Equal(new[] { "Navy", "White" }, product.GetProperty("colours").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.Equal("#1F2A44", product.GetProperty("colours")[0].GetProperty("swatchHex").GetString());

        Assert.True((await Errors(await browser.PostAsync($"{Products}/{id}/colours", new { name = "navy", swatchHex = "#000000" }))).TryGetProperty("name", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Products}/{id}/colours", new { name = "Teal", swatchHex = "teal" }))).TryGetProperty("swatchHex", out _));

        var renamed = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Products}/{id}/colours/{navy}", new { name = "Midnight Navy", swatchHex = "#101A33", sortOrder = 5 }));
        Assert.Equal("Midnight Navy", renamed.GetProperty("colours").EnumerateArray().Last().GetProperty("name").GetString());
    }

    [Fact]
    public async Task The_whole_matrix_is_saved_with_pattern_SKUs_and_stock_recorded_as_movements()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (id, navy, white) = await OxfordAsync(browser);

        var saved = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Products}/{id}/variants", new { variants = Matrix(navy, white) }));

        var variants = saved.GetProperty("variants").EnumerateArray().ToList();
        Assert.Equal(10, variants.Count);
        var prefix = $"SS-{Guid.Parse(id).ToString("N")[^8..].ToUpperInvariant()}-";
        Assert.Contains(variants, v => v.GetProperty("sku").GetString() == prefix + "NAVY-M");
        Assert.All(variants, v => Assert.Equal(5, v.GetProperty("onHand").GetInt32()));
        Assert.Equal(new[] { "S", "M", "L", "XL", "XXL" }, variants.Where(v => v.GetProperty("colourId").GetGuid() == navy).Select(v => v.GetProperty("size").GetString()));
        Assert.Equal(10, await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM inventory.movements m JOIN catalog.variants v ON v.id = m.variant_id WHERE v.product_id = @p AND m.reason = 'admin_set' AND m.delta = 5", ("p", Guid.Parse(id))));
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'product.variants_saved' AND entity_id = @id", ("id", id)));
    }

    [Fact]
    public async Task Saving_again_updates_in_place_switches_off_left_out_sizes_and_records_only_real_stock_changes()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (id, navy, white) = await OxfordAsync(browser);
        await Ok(await browser.SendAsync(HttpMethod.Put, $"{Products}/{id}/variants", new { variants = Matrix(navy, white) }));
        var firstIds = (await Ok(await browser.GetAsync($"{Products}/{id}"))).GetProperty("variants").EnumerateArray().Select(v => v.GetProperty("id").GetGuid()).ToHashSet();

        var cells = new object[]
        {
            new { colourId = navy, size = "M", priceMinor = 99900L, compareAtMinor = 129900L, onHand = 8 },
            new { colourId = navy, size = "L", priceMinor = 99900L },
            new { colourId = white, size = "m", priceMinor = 99900L, sku = "custom-white-m" },
        };
        var saved = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Products}/{id}/variants", new { variants = cells }));

        var variants = saved.GetProperty("variants").EnumerateArray().ToList();
        Assert.Equal(10, variants.Count); // nothing deleted
        Assert.Equal(firstIds, variants.Select(v => v.GetProperty("id").GetGuid()).ToHashSet());
        Assert.Equal(3, variants.Count(v => v.GetProperty("isActive").GetBoolean()));
        var navyM = variants.Single(v => v.GetProperty("colourId").GetGuid() == navy && v.GetProperty("size").GetString() == "M");
        Assert.Equal((99900, 129900, 8), (navyM.GetProperty("priceMinor").GetInt64(), navyM.GetProperty("compareAtMinor").GetInt64(), navyM.GetProperty("onHand").GetInt32()));
        Assert.Equal(5, variants.Single(v => v.GetProperty("colourId").GetGuid() == navy && v.GetProperty("size").GetString() == "L").GetProperty("onHand").GetInt32()); // not sent: unchanged
        Assert.Equal("CUSTOM-WHITE-M", variants.Single(v => v.GetProperty("colourId").GetGuid() == white && v.GetProperty("size").GetString() == "M").GetProperty("sku").GetString());
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM inventory.movements WHERE variant_id = @v AND delta = 3", ("v", navyM.GetProperty("id").GetGuid())));

        // The live price on the storefront follows at once.
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE catalog.products SET status = 'active' WHERE id = @p", ("p", Guid.Parse(id)));
        var availability = await Browser.ReadAsync(await api.NewBrowserClient().GetAsync($"/api/v1/catalog/products/{id}/availability"));
        Assert.Equal(99900, availability.GetProperty("variants").EnumerateArray().First(v => v.GetProperty("variantId").GetGuid() == navyM.GetProperty("id").GetGuid()).GetProperty("priceMinor").GetInt64());
    }

    [Fact]
    public async Task Every_bad_cell_is_reported_by_position_and_nothing_is_saved()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (id, navy, white) = await OxfordAsync(browser);
        var (otherId, otherNavy, _) = await OxfordAsync(browser);
        await Ok(await browser.SendAsync(HttpMethod.Put, $"{Products}/{otherId}/variants", new { variants = new[] { new { colourId = otherNavy, size = "M", priceMinor = 100L, sku = "TAKEN-SKU-1", barcode = "8901234567890" } } }));

        var cells = new object[]
        {
            new { colourId = navy, size = "XXXXL", priceMinor = 100L },
            new { colourId = otherNavy, size = "M", priceMinor = 100L },
            new { colourId = navy, size = "M", priceMinor = 0L },
            new { colourId = navy, size = "L", priceMinor = 1000L, compareAtMinor = 900L },
            new { colourId = navy, size = "S", priceMinor = 100L, sku = "bad sku!" },
            new { colourId = white, size = "S", priceMinor = 100L, sku = "TAKEN-SKU-1" },
            new { colourId = white, size = "M", priceMinor = 100L, barcode = "12" },
            new { colourId = white, size = "L", priceMinor = 100L, barcode = "8901234567890" },
            new { colourId = white, size = "XL", priceMinor = 100L, onHand = -1 },
            new { colourId = white, size = "XL", priceMinor = 100L },
        };
        var errors = await Errors(await browser.SendAsync(HttpMethod.Put, $"{Products}/{id}/variants", new { variants = cells }));

        foreach (var key in new[] { "variants[0].size", "variants[1].colourId", "variants[2].priceMinor", "variants[3].compareAtMinor", "variants[4].sku", "variants[5].sku", "variants[6].barcode", "variants[7].barcode", "variants[8].onHand", "variants[9].size" })
        {
            Assert.True(errors.TryGetProperty(key, out _), $"no error for {key}: {errors}");
        }

        Assert.Empty((await Ok(await browser.GetAsync($"{Products}/{id}"))).GetProperty("variants").EnumerateArray());
    }

    [Fact]
    public async Task On_hand_cannot_go_below_what_is_reserved_and_then_the_whole_save_is_undone()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (id, navy, white) = await OxfordAsync(browser);
        await Ok(await browser.SendAsync(HttpMethod.Put, $"{Products}/{id}/variants", new { variants = Matrix(navy, white, onHand: 5) }));
        var navyM = (await Ok(await browser.GetAsync($"{Products}/{id}"))).GetProperty("variants").EnumerateArray()
            .Single(v => v.GetProperty("colourId").GetGuid() == navy && v.GetProperty("size").GetString() == "M").GetProperty("id").GetGuid();
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE inventory.stock SET reserved = 3 WHERE variant_id = @v", ("v", navyM));

        var errors = await Errors(await browser.SendAsync(HttpMethod.Put, $"{Products}/{id}/variants", new { variants = Matrix(navy, white, price: 77700, onHand: 1) }));

        Assert.Contains(errors.EnumerateObject(), e => e.Name.EndsWith(".onHand", StringComparison.Ordinal) && e.Value[0].GetString()!.Contains("3 are reserved"));
        var after = (await Ok(await browser.GetAsync($"{Products}/{id}"))).GetProperty("variants").EnumerateArray().ToList();
        Assert.All(after, v => Assert.Equal(129900, v.GetProperty("priceMinor").GetInt64())); // prices rolled back too
    }

    [Fact]
    public async Task A_colour_with_stock_cannot_be_deleted_but_an_empty_one_goes_with_its_sizes_and_photos()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (id, navy, white) = await OxfordAsync(browser);
        await Ok(await browser.SendAsync(HttpMethod.Put, $"{Products}/{id}/variants", new { variants = Matrix(navy, white, onHand: 2) }));
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.media (id, product_id, colour_id, kind, original_key, status) VALUES (gen_random_uuid(), @p, @c, 'packshot', 'k', 'ready')",
            ("p", Guid.Parse(id)), ("c", white));

        Assert.True((await Errors(await browser.SendAsync(HttpMethod.Delete, $"{Products}/{id}/colours/{white}"))).TryGetProperty("colour", out _));

        var whiteAtZero = Sizes.Select(size => new { colourId = white, size, priceMinor = 129900L, onHand = 0 }).ToArray();
        await Ok(await browser.SendAsync(HttpMethod.Put, $"{Products}/{id}/variants", new { variants = whiteAtZero }));
        var deleted = await Ok(await browser.SendAsync(HttpMethod.Delete, $"{Products}/{id}/colours/{white}"));

        Assert.DoesNotContain(deleted.GetProperty("colours").EnumerateArray(), c => c.GetProperty("id").GetGuid() == white);
        Assert.DoesNotContain(deleted.GetProperty("variants").EnumerateArray(), v => v.GetProperty("colourId").GetGuid() == white);
        Assert.Empty(deleted.GetProperty("media").EnumerateArray()); // marked deleted, so not shown
        Assert.Equal(0, await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM inventory.stock s WHERE NOT EXISTS (SELECT 1 FROM catalog.variants v WHERE v.id = s.variant_id)"));
    }

    [Theory]
    [InlineData(AdminRole.Support)]
    [InlineData(AdminRole.Fulfilment)]
    public async Task A_role_without_catalog_write_cannot_change_a_price(AdminRole role)
    {
        // M2 acceptance check, now that the endpoint exists: "A Support user gets 403 when trying to edit a product price."
        await using var api = new AuthApi(db.ConnectionString);
        var merch = await SignedIn(api);
        var (id, navy, white) = await OxfordAsync(merch);
        await Ok(await merch.SendAsync(HttpMethod.Put, $"{Products}/{id}/variants", new { variants = Matrix(navy, white) }));
        var other = await SignedIn(api, role);

        var response = await other.SendAsync(HttpMethod.Put, $"{Products}/{id}/variants", new { variants = Matrix(navy, white, price: 100) });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("FORBIDDEN", (await Browser.ReadAsync(response)).GetProperty("code").GetString());
        Assert.Equal(129900, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT min(price_minor) FROM catalog.variants WHERE product_id = @p", ("p", Guid.Parse(id))));
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync($"{Products}/{id}/colours", new { name = "Red", swatchHex = "#FF0000" })).StatusCode);
    }
}
