using System.Net;
using System.Text;
using System.Text.Json;
using StyleStore.Identity.Domain;

namespace StyleStore.IntegrationTests;

/// <summary>POST /admin/products/import: CSV of variants → draft products, with a dry run first.</summary>
[Collection(PostgresCollection.Name)]
public class ProductImportApiTests(PostgresFixture db)
{
    private const string Import = "/api/v1/admin/products/import";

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

    private static async Task<JsonElement> Problem(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"expected 400, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await Browser.ReadAsync(response);
    }

    private static StringContent Csv(string text) => new(text, Encoding.UTF8, "text/csv");

    private static string Token() => $"i{Guid.NewGuid():N}"[..10];

    private static async Task<string> CategoryAsync(Browser browser, string name, string? slug = null)
    {
        var response = await browser.PostAsync("/api/v1/admin/categories", new { name, slug });
        if (response.StatusCode == HttpStatusCode.Created)
        {
            return (await Browser.ReadAsync(response)).GetProperty("slug").GetString()!;
        }

        Assert.NotNull(slug); // only an explicit slug may already exist (made by an earlier test in this run)
        return slug;
    }

    private Task<long> ProductsTitledAsync(string token) =>
        TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM catalog.products WHERE title LIKE '%' || @t || '%'", ("t", token));

    [Fact]
    public async Task A_dry_run_reports_every_row_and_the_real_run_creates_draft_products_with_colours_sizes_prices_and_stock()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var category = await CategoryAsync(browser, $"Shirts {token}");
        var csv =
            $"""
            title,category,colour,size,price,stock,sku,product_type,compare_at,colour_hex,fit,material,tags
            "Oxford, Button-down {token}",{category},Navy,M,1299,5,,shirt,1599,,Regular,Oxford cotton,office|formal
            "Oxford, Button-down {token}",{category},Navy,L,1299,0,,shirt,1599,,,,
            "Oxford, Button-down {token}",{category},Sage,M,"1,349.50",2,SAGE-{token.ToUpperInvariant()}-M,shirt,,#9CAF88,,,
            Linen Camp Shirt {token},Shirts {token},White,XL,₹999,7,,shirt,,,Relaxed,Linen,
            """;

        var dry = await Ok(await browser.PostAsync($"{Import}?dryRun=true", Csv(csv)));
        Assert.False(dry.GetProperty("applied").GetBoolean());
        Assert.Equal(2, dry.GetProperty("products").GetInt32());
        Assert.Equal(4, dry.GetProperty("variants").GetInt32());
        Assert.Equal(0, dry.GetProperty("errors").GetInt32());
        Assert.Equal(new[] { 2, 3, 4, 5 }, dry.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("line").GetInt32()));
        Assert.Equal(0, await ProductsTitledAsync(token));
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'products.import_checked' AND (after ->> 'rows')::int = 4 AND (after ->> 'products')::int = 2"));

        var applied = await Ok(await browser.PostAsync($"{Import}?dryRun=false", Csv(csv)));
        Assert.True(applied.GetProperty("applied").GetBoolean());
        var ids = applied.GetProperty("productIds").EnumerateArray().Select(i => i.GetGuid()).ToList();
        Assert.Equal(2, ids.Count);

        var oxford = await Ok(await browser.GetAsync($"/api/v1/admin/products/{ids[0]}"));
        Assert.Equal($"Oxford, Button-down {token}", oxford.GetProperty("title").GetString());
        Assert.Equal("draft", oxford.GetProperty("status").GetString());
        Assert.Equal("shirt", oxford.GetProperty("productType").GetString());
        Assert.Equal("Regular", oxford.GetProperty("attributes").GetProperty("fit").GetString());
        Assert.Equal(new[] { "office", "formal" }, oxford.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        var colours = oxford.GetProperty("colours").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!, c => c.GetProperty("swatchHex").GetString());
        Assert.Equal("#1F2A44", colours["Navy"]); // known colour name
        Assert.Equal("#9CAF88", colours["Sage"]); // colour_hex column
        var variants = oxford.GetProperty("variants").EnumerateArray().ToList();
        Assert.Equal(3, variants.Count);
        var navyM = variants.Single(v => v.GetProperty("size").GetString() == "M" && v.GetProperty("priceMinor").GetInt64() == 129900);
        Assert.Equal(159900, navyM.GetProperty("compareAtMinor").GetInt64());
        Assert.Equal(5, navyM.GetProperty("onHand").GetInt32());
        Assert.Equal($"SS-{ids[0].ToString("N")[^8..].ToUpperInvariant()}-NAVY-M", navyM.GetProperty("sku").GetString());
        Assert.Contains(variants, v => v.GetProperty("sku").GetString() == $"SAGE-{token.ToUpperInvariant()}-M" && v.GetProperty("priceMinor").GetInt64() == 134950);

        var linen = await Ok(await browser.GetAsync($"/api/v1/admin/products/{ids[1]}"));
        Assert.Equal(99900, linen.GetProperty("variants")[0].GetProperty("priceMinor").GetInt64());
        Assert.Single(linen.GetProperty("categoryIds").EnumerateArray());

        Assert.Equal(3, await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM inventory.movements m JOIN catalog.variants v ON v.id = m.variant_id WHERE m.reason = 'csv_import' AND v.product_id = ANY(@ids)", ("ids", ids.ToArray())));
        Assert.Equal(2, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'product.created' AND entity_id = ANY(@ids)", ("ids", ids.Select(i => i.ToString()).ToArray())));
        Assert.Equal(2, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.outbox_messages WHERE type = 'ProductChanged' AND payload ->> 'productId' = ANY(@ids)", ("ids", ids.Select(i => i.ToString()).ToArray())));

        // The same file again: the titles exist now.
        var again = await Ok(await browser.PostAsync(Import, Csv(csv)));
        Assert.Equal(4, again.GetProperty("errors").GetInt32());
        Assert.Contains("already exists", again.GetProperty("lines")[0].GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_row_problem_is_reported_and_nothing_is_created_while_any_remain()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var category = await CategoryAsync(browser, $"Shirts {token}");
        var existing = await Ok(await browser.PostAsync("/api/v1/admin/products", new { title = $"Existing {token}", productType = "shirt", attributes = new { fit = "Regular", material = "Cotton" } }), HttpStatusCode.Created);
        var navy = (await Ok(await browser.PostAsync($"/api/v1/admin/products/{existing.GetProperty("id").GetString()}/colours", new { name = "Navy", swatchHex = "#1F2A44" }), HttpStatusCode.Created))
            .GetProperty("colours")[0].GetProperty("id").GetGuid();
        var takenSku = $"TAKEN-{token.ToUpperInvariant()}";
        await Ok(await browser.SendAsync(HttpMethod.Put, $"/api/v1/admin/products/{existing.GetProperty("id").GetString()}/variants",
            new { variants = new[] { new { colourId = navy, size = "M", priceMinor = 99900L, sku = takenSku } } }));

        var csv =
            $"""
            title,category,colour,size,price,stock,sku,product_type,fit,material
            Tee {token},{category},Black,M,999,3,,shirt,Regular,Cotton
            Tee {token},{category},Black,M,999,3,,shirt,Regular,Cotton
            Tee {token},{category},Black,XXXL,999,3,,shirt,,
            Tee {token},{category},Black,S,free,-1,,shirt,Slim,
            Bare {token},{category},Grey,M,999,1,,shirt,,
            Dup {token},{category},Grey,M,999,1,DUP-{token.ToUpperInvariant()},shirt,Regular,Cotton
            Dup {token},{category},Grey,L,999,1,DUP-{token.ToUpperInvariant()},shirt,Regular,Cotton
            Taken {token},{category},Grey,M,999,1,{takenSku},shirt,Regular,Cotton
            Lost {token},Nowhere,Grey,M,999,1,,shirt,Regular,Cotton
            Kurta {token},{category},Grey,M,999,1,,kurta,Regular,Cotton
            Existing {token},{category},Grey,M,999,1,,shirt,Regular,Cotton
            """;

        var report = await Ok(await browser.PostAsync(Import, Csv(csv)));
        var errors = report.GetProperty("lines").EnumerateArray().ToDictionary(l => l.GetProperty("line").GetInt32(), l => l.GetProperty("error").GetString());
        Assert.Null(errors[2]);
        Assert.Contains("listed twice", errors[3], StringComparison.Ordinal);
        Assert.Contains("sizes are", errors[4], StringComparison.Ordinal);
        Assert.Contains("Price", errors[5], StringComparison.Ordinal);
        Assert.Contains("Stock", errors[5], StringComparison.Ordinal);
        Assert.Contains("fit is \"Regular\"", errors[5], StringComparison.Ordinal); // a different fit on a later row
        Assert.Contains("fit", errors[6], StringComparison.Ordinal); // required attributes missing for "Bare"
        Assert.Contains("more than once", errors[7], StringComparison.Ordinal);
        Assert.Contains("more than once", errors[8], StringComparison.Ordinal);
        Assert.Contains("Another product already uses this SKU", errors[9], StringComparison.Ordinal);
        Assert.Contains("Unknown category", errors[10], StringComparison.Ordinal);
        Assert.Contains("Unknown product type", errors[11], StringComparison.Ordinal);
        Assert.Contains("already exists", errors[12], StringComparison.Ordinal);

        var refused = await Problem(await browser.PostAsync($"{Import}?dryRun=false", Csv(csv)));
        Assert.Equal("VALIDATION_FAILED", refused.GetProperty("code").GetString());
        Assert.True(refused.GetProperty("errors").TryGetProperty("file", out _));
        Assert.True(refused.GetProperty("report").GetProperty("errors").GetInt32() >= 10);
        Assert.Equal(1, await ProductsTitledAsync(token)); // only the product made above
    }

    [Fact]
    public async Task The_product_type_can_come_from_the_category()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var jackets = await CategoryAsync(browser, "Jackets", "jackets");
        var other = await CategoryAsync(browser, $"Outerwear {token}");

        var report = await Ok(await browser.PostAsync(Import, Csv(
            $"""
            title,category,colour,size,price,stock,fit,material
            Bomber {token},{jackets},Olive,M,2999,2,Regular,Nylon
            Parka {token},{other},Olive,M,4999,2,Regular,Nylon
            """)));

        var lines = report.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(JsonValueKind.Null, lines[0].GetProperty("error").ValueKind); // jackets → jacket
        Assert.Contains("product_type", lines[1].GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_file_needs_the_columns()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);

        var missing = await Problem(await browser.PostAsync(Import, Csv("title,colour,size\nA,Black,M\n")));
        Assert.Contains("Missing columns: category, price, stock", missing.GetProperty("errors").GetProperty("file")[0].GetString(), StringComparison.Ordinal);
        var unknown = await Problem(await browser.PostAsync(Import, Csv("title,category,colour,size,price,stock,warehouse\n")));
        Assert.Contains("Unknown columns: warehouse", unknown.GetProperty("errors").GetProperty("file")[0].GetString(), StringComparison.Ordinal);
        var empty = await Problem(await browser.PostAsync(Import, Csv("title,category,colour,size,price,stock\n")));
        Assert.Contains("no rows", empty.GetProperty("errors").GetProperty("file")[0].GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Importing_products_needs_catalog_write()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var support = await SignedIn(api, AdminRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync(Import, Csv("title\n"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.NewBrowser().PostAsync(Import, Csv("title\n"))).StatusCode);
    }
}
