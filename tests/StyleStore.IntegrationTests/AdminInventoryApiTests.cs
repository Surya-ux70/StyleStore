using System.Net;
using System.Text;
using System.Text.Json;
using StyleStore.Identity.Domain;

namespace StyleStore.IntegrationTests;

/// <summary>The admin inventory page API: grid, adjustments with a reason, thresholds, CSV export and import, and roles.</summary>
[Collection(PostgresCollection.Name)]
public class AdminInventoryApiTests(PostgresFixture db)
{
    private const string Inventory = "/api/v1/admin/inventory";
    private const string Products = "/api/v1/admin/products";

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

    /// <summary>A shirt titled "{token} Shirt" in Navy, sizes S, M and L, each with <paramref name="onHand"/> units. Returns size → (variant id, SKU).</summary>
    private static async Task<(string ProductId, Dictionary<string, (Guid Id, string Sku)> Variants)> ShirtAsync(Browser browser, string token, int onHand = 5)
    {
        var product = await Ok(await browser.PostAsync(Products, new { title = $"{token} Shirt", productType = "shirt", attributes = new { fit = "Regular", material = "Cotton" } }), HttpStatusCode.Created);
        var id = product.GetProperty("id").GetString()!;
        var withColour = await Ok(await browser.PostAsync($"{Products}/{id}/colours", new { name = "Navy", swatchHex = "#1F2A44" }), HttpStatusCode.Created);
        var navy = withColour.GetProperty("colours")[0].GetProperty("id").GetGuid();
        var saved = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Products}/{id}/variants", new
        {
            variants = new[] { "S", "M", "L" }.Select(size => new { colourId = navy, size, priceMinor = 99900L, onHand }).ToArray(),
        }));
        var variants = saved.GetProperty("variants").EnumerateArray()
            .ToDictionary(v => v.GetProperty("size").GetString()!, v => (v.GetProperty("id").GetGuid(), v.GetProperty("sku").GetString()!));
        return (id, variants);
    }

    private static string Token() => $"Inv{Guid.NewGuid():N}"[..14];

    private static StringContent Csv(string text) => new(text, Encoding.UTF8, "text/csv");

    private Task<int> OnHandAsync(Guid variantId) =>
        TestDb.ScalarAsync<int>(db.ConnectionString, "SELECT on_hand FROM inventory.stock WHERE variant_id = @v", ("v", variantId));

    private Task<long> ProductChangedCountAsync(string productId) =>
        TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.outbox_messages WHERE type = 'ProductChanged' AND payload ->> 'productId' = @id", ("id", productId));

    [Fact]
    public async Task The_grid_lists_variants_with_stock_and_searches_by_title_or_SKU_with_cursor_paging()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var (productId, variants) = await ShirtAsync(browser, token);
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE inventory.stock SET reserved = 2 WHERE variant_id = @v", ("v", variants["M"].Id));

        var page = await Ok(await browser.GetAsync($"{Inventory}?q={token}"));
        Assert.Equal(3, page.GetProperty("total").GetInt64());
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(variants.Values.Select(v => v.Sku).Order(StringComparer.Ordinal), items.Select(i => i.GetProperty("sku").GetString()));
        var m = items.Single(i => i.GetProperty("size").GetString() == "M");
        Assert.Equal(productId, m.GetProperty("productId").GetString());
        Assert.Equal($"{token} Shirt", m.GetProperty("productTitle").GetString());
        Assert.Equal("Navy", m.GetProperty("colour").GetString());
        Assert.Equal(5, m.GetProperty("onHand").GetInt32());
        Assert.Equal(2, m.GetProperty("reserved").GetInt32());
        Assert.Equal(3, m.GetProperty("available").GetInt32());
        Assert.Equal(3, m.GetProperty("lowStockThreshold").GetInt32());
        Assert.True(m.GetProperty("low").GetBoolean()); // 3 available, threshold 3

        // SKU prefix search, case-insensitive; a wildcard in the search is taken literally.
        var bySku = await Ok(await browser.GetAsync($"{Inventory}?q={variants["L"].Sku.ToLowerInvariant()}"));
        Assert.Equal(variants["L"].Sku, Assert.Single(bySku.GetProperty("items").EnumerateArray()).GetProperty("sku").GetString());
        Assert.Equal(0, (await Ok(await browser.GetAsync($"{Inventory}?q={token[..5]}%25Nothing"))).GetProperty("total").GetInt64());

        // Pages of 2 then 1, no overlap.
        var first = await Ok(await browser.GetAsync($"{Inventory}?q={token}&limit=2"));
        var cursor = first.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        var second = await Ok(await browser.GetAsync($"{Inventory}?q={token}&limit=2&cursor={cursor}"));
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
        var all = first.GetProperty("items").EnumerateArray().Concat(second.GetProperty("items").EnumerateArray()).Select(i => i.GetProperty("sku").GetString()).ToList();
        Assert.Equal(3, all.Distinct().Count());

        Assert.True((await Problem(await browser.GetAsync($"{Inventory}?cursor=bm9wZQ"))).GetProperty("errors").TryGetProperty("cursor", out _));
    }

    [Fact]
    public async Task The_low_stock_filter_follows_each_variants_threshold()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var (productId, variants) = await ShirtAsync(browser, token, onHand: 5);

        Assert.Equal(0, (await Ok(await browser.GetAsync($"{Inventory}?q={token}&lowStock=true"))).GetProperty("total").GetInt64());

        var changed = await Ok(await browser.PatchAsync($"{Inventory}/{variants["S"].Id}", new { lowStockThreshold = 5 }));
        Assert.Equal(5, changed.GetProperty("lowStockThreshold").GetInt32());
        Assert.True(changed.GetProperty("low").GetBoolean());

        var low = await Ok(await browser.GetAsync($"{Inventory}?q={token}&lowStock=true"));
        Assert.Equal(variants["S"].Sku, Assert.Single(low.GetProperty("items").EnumerateArray()).GetProperty("sku").GetString());
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'stock.threshold_changed' AND entity_id = @id", ("id", variants["S"].Id.ToString())));
        Assert.True(await ProductChangedCountAsync(productId) > 0);

        Assert.True((await Problem(await browser.PatchAsync($"{Inventory}/{variants["S"].Id}", new { lowStockThreshold = -1 }))).GetProperty("errors").TryGetProperty("lowStockThreshold", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.PatchAsync($"{Inventory}/{Guid.NewGuid()}", new { lowStockThreshold = 2 })).StatusCode);
    }

    [Fact]
    public async Task Adjustments_set_or_change_the_count_with_a_reason_and_record_a_movement_audit_and_event()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api, AdminRole.Fulfilment);
        var merchandiser = await SignedIn(api);
        var (productId, variants) = await ShirtAsync(merchandiser, Token());
        var variant = variants["M"].Id;
        var eventsBefore = await ProductChangedCountAsync(productId);

        var set = await Ok(await browser.PostAsync($"{Inventory}/adjustments", new { variantId = variant, setOnHand = 12, reason = "Recount after delivery" }));
        Assert.Equal(12, set.GetProperty("onHand").GetInt32());
        var added = await Ok(await browser.PostAsync($"{Inventory}/adjustments", new { variantId = variant, delta = -2, reason = "Two damaged in store" }));
        Assert.Equal(10, added.GetProperty("onHand").GetInt32());
        Assert.Equal(10, await OnHandAsync(variant));

        var movements = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT delta, reason FROM inventory.movements WHERE variant_id = @v ORDER BY created_at, id", r => (r.GetInt32(0), r.GetString(1)), ("v", variant));
        Assert.Equal(new[] { (5, "admin_set"), (7, "Recount after delivery"), (-2, "Two damaged in store") }, movements);
        Assert.Equal(2, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'stock.adjusted' AND entity_id = @id", ("id", variant.ToString())));
        var audit = await TestDb.ScalarAsync<string>(db.ConnectionString,
            "SELECT before::text || ' ' || after::text FROM platform.audit_log WHERE action = 'stock.adjusted' AND entity_id = @id ORDER BY created_at LIMIT 1", ("id", variant.ToString()));
        Assert.Contains("\"onHand\": 5", audit, StringComparison.Ordinal);
        Assert.Contains("\"onHand\": 12", audit, StringComparison.Ordinal);
        Assert.Equal(eventsBefore + 2, await ProductChangedCountAsync(productId));
    }

    [Fact]
    public async Task Adjustments_need_a_reason_one_kind_of_change_and_never_go_below_what_is_reserved()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (_, variants) = await ShirtAsync(browser, Token());
        var variant = variants["L"].Id;
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE inventory.stock SET reserved = 3 WHERE variant_id = @v", ("v", variant));

        var noReason = (await Problem(await browser.PostAsync($"{Inventory}/adjustments", new { variantId = variant, setOnHand = 4, reason = "x" }))).GetProperty("errors");
        Assert.True(noReason.TryGetProperty("reason", out _));
        var both = (await Problem(await browser.PostAsync($"{Inventory}/adjustments", new { variantId = variant, setOnHand = 4, delta = 1, reason = "Recount" }))).GetProperty("errors");
        Assert.True(both.TryGetProperty("setOnHand", out _));
        var zero = (await Problem(await browser.PostAsync($"{Inventory}/adjustments", new { variantId = variant, delta = 0, reason = "Recount" }))).GetProperty("errors");
        Assert.True(zero.TryGetProperty("delta", out _));
        Assert.True((await Problem(await browser.PostAsync($"{Inventory}/adjustments", new { setOnHand = 4, reason = "Recount" }))).GetProperty("errors").TryGetProperty("variantId", out _));

        var belowReserved = (await Problem(await browser.PostAsync($"{Inventory}/adjustments", new { variantId = variant, setOnHand = 2, reason = "Recount" }))).GetProperty("errors");
        Assert.Contains("3 are reserved", belowReserved.GetProperty("setOnHand")[0].GetString(), StringComparison.Ordinal);
        var tooMany = (await Problem(await browser.PostAsync($"{Inventory}/adjustments", new { variantId = variant, delta = -3, reason = "Lost" }))).GetProperty("errors");
        Assert.True(tooMany.TryGetProperty("delta", out _));
        Assert.Equal(5, await OnHandAsync(variant));
        Assert.Equal(0, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'stock.adjusted' AND entity_id = @id", ("id", variant.ToString())));

        Assert.Equal(HttpStatusCode.NotFound, (await browser.PostAsync($"{Inventory}/adjustments", new { variantId = Guid.NewGuid(), delta = 1, reason = "Recount" })).StatusCode);
    }

    [Fact]
    public async Task Export_is_a_CSV_of_every_variant_with_its_stock()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var (_, variants) = await ShirtAsync(browser, token, onHand: 7);

        var response = await browser.GetAsync($"{Inventory}/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("inventory.csv", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName);
        var lines = (await response.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("sku,product,colour,size,on_hand,reserved,available", lines[0]);
        Assert.Contains($"{variants["M"].Sku},{token} Shirt,Navy,M,7,0,7", lines);
    }

    [Fact]
    public async Task Import_dry_run_reports_every_line_and_changes_nothing()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (_, variants) = await ShirtAsync(browser, Token());
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE inventory.stock SET reserved = 4 WHERE variant_id = @v", ("v", variants["L"].Id));
        var csv = $"sku,on_hand\n{variants["S"].Sku},9\n{variants["M"].Sku.ToLowerInvariant()},5\n{variants["L"].Sku},1\nNOPE-1,3\n{variants["S"].Sku},2\n{variants["M"].Sku},-4\n";

        var report = await Ok(await browser.PostAsync($"{Inventory}/import?dryRun=true", Csv(csv)));

        Assert.False(report.GetProperty("applied").GetBoolean());
        Assert.Equal(1, report.GetProperty("changed").GetInt32());
        Assert.Equal(1, report.GetProperty("unchanged").GetInt32());
        Assert.Equal(4, report.GetProperty("errors").GetInt32());
        var lines = report.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(new[] { 2, 3, 4, 5, 6, 7 }, lines.Select(l => l.GetProperty("line").GetInt32()));
        Assert.Equal(5, lines[0].GetProperty("before").GetInt32());
        Assert.Equal(9, lines[0].GetProperty("after").GetInt32());
        Assert.Contains("4 are reserved", lines[2].GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Contains("No variant", lines[3].GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Contains("more than once", lines[4].GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Contains("whole number", lines[5].GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Equal(5, await OnHandAsync(variants["S"].Id));
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM platform.audit_log WHERE action = 'stock.import_checked' AND (after ->> 'errors')::int = 4 AND (after ->> 'lines')::int = 6"));

        // Without dryRun the default is still a dry run.
        Assert.False((await Ok(await browser.PostAsync($"{Inventory}/import", Csv($"sku,on_hand\n{variants["S"].Sku},9\n")))).GetProperty("applied").GetBoolean());
        Assert.Equal(5, await OnHandAsync(variants["S"].Id));
    }

    [Fact]
    public async Task Import_applies_every_line_in_one_go_or_nothing_at_all()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var (productId, variants) = await ShirtAsync(browser, Token());

        var refused = await Problem(await browser.PostAsync($"{Inventory}/import?dryRun=false", Csv($"sku,on_hand\n{variants["S"].Sku},9\nNOPE-2,1\n")));
        Assert.Equal("VALIDATION_FAILED", refused.GetProperty("code").GetString());
        Assert.True(refused.GetProperty("errors").TryGetProperty("file", out _));
        Assert.Equal(1, refused.GetProperty("report").GetProperty("errors").GetInt32());
        Assert.Equal(5, await OnHandAsync(variants["S"].Id));

        var eventsBefore = await ProductChangedCountAsync(productId);
        var applied = await Ok(await browser.PostAsync($"{Inventory}/import?dryRun=false", Csv($"﻿sku,on_hand\r\n{variants["S"].Sku},9\r\n{variants["M"].Sku},0\r\n{variants["L"].Sku},5\r\n")));
        Assert.True(applied.GetProperty("applied").GetBoolean());
        Assert.Equal(2, applied.GetProperty("changed").GetInt32());
        Assert.Equal(1, applied.GetProperty("unchanged").GetInt32());
        Assert.Equal(9, await OnHandAsync(variants["S"].Id));
        Assert.Equal(0, await OnHandAsync(variants["M"].Id));
        Assert.Equal(2, await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM inventory.movements WHERE reason = 'csv_import' AND variant_id = ANY(@ids)", ("ids", variants.Values.Select(v => v.Id).ToArray())));
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM platform.audit_log WHERE action = 'stock.imported' AND after::text LIKE '%' || @sku || '%'", ("sku", variants["S"].Sku)));
        Assert.Equal(eventsBefore + 1, await ProductChangedCountAsync(productId)); // one event per product, not per line
    }

    [Fact]
    public async Task Import_needs_the_header_row()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);

        var problem = await Problem(await browser.PostAsync($"{Inventory}/import", Csv("SKU1,4\n")));
        Assert.Contains("sku,on_hand", problem.GetProperty("errors").GetProperty("file")[0].GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Inventory_is_for_merchandisers_fulfilment_and_owners_only()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var support = await SignedIn(api, AdminRole.Support);

        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync(Inventory)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync($"{Inventory}/export")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync($"{Inventory}/adjustments", new { variantId = Guid.NewGuid(), delta = 1, reason = "Recount" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PatchAsync($"{Inventory}/{Guid.NewGuid()}", new { lowStockThreshold = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync($"{Inventory}/import", Csv("sku,on_hand\n"))).StatusCode);

        var owner = await SignedIn(api, AdminRole.Owner);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"{Inventory}?limit=1")).StatusCode);

        var anonymous = api.NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Inventory)).StatusCode);
    }
}
