using System.Net;
using System.Text.Json;
using StyleStore.Identity.Domain;

namespace StyleStore.IntegrationTests;

/// <summary>The admin product API: create, edit, validate, publish rules, status changes, list and preview.</summary>
[Collection(PostgresCollection.Name)]
public class AdminProductsApiTests(PostgresFixture db)
{
    private const string Products = "/api/v1/admin/products";

    private static string Unique(string title) => $"{title} {Guid.NewGuid().ToString("N")[..8]}";

    private static object Shirt(string title, object? extra = null) => new
    {
        title,
        productType = "shirt",
        attributes = new { fit = "Slim", material = "Cotton" },
    };

    private async Task<Browser> Merchandiser(AuthApi api, AdminRole role = AdminRole.Merchandiser)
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

    /// <summary>Makes a product publishable: a colour with a ready photo, an active priced variant with stock, and a size chart.</summary>
    private async Task MakePublishableAsync(Guid productId)
    {
        await TestDb.ExecAsync(db.ConnectionString,
            """
            WITH chart AS (INSERT INTO catalog.size_charts (id, name, measurements) VALUES (gen_random_uuid(), 'Shirt chart', '{}') RETURNING id),
                 colour AS (INSERT INTO catalog.colours (id, product_id, name, swatch_hex) VALUES (gen_random_uuid(), @p, 'Navy', '#1F2A44') RETURNING id),
                 variant AS (INSERT INTO catalog.variants (id, product_id, colour_id, size, size_sort, sku, price_minor, weight_grams)
                             SELECT gen_random_uuid(), @p, colour.id, 'M', 2, 'SKU-' || replace(gen_random_uuid()::text, '-', ''), 129900, 250 FROM colour RETURNING id),
                 stock AS (INSERT INTO inventory.stock (variant_id, on_hand) SELECT id, 5 FROM variant),
                 photo AS (INSERT INTO catalog.media (id, product_id, colour_id, kind, original_key, status, variant_keys)
                           SELECT gen_random_uuid(), @p, colour.id, 'packshot', 'k', 'ready', '{"card":{"webp":"c.webp"}}' FROM colour)
            UPDATE catalog.products SET size_chart_id = (SELECT id FROM chart) WHERE id = @p
            """, ("p", productId));
    }

    [Fact]
    public async Task Creating_a_product_makes_a_draft_with_a_slug_the_type_s_HSN_an_audit_row_and_a_change_event()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await Merchandiser(api);
        var title = Unique("Oxford Shirt");

        var created = await Ok(await browser.PostAsync(Products, Shirt(title)), HttpStatusCode.Created);

        Assert.Equal("draft", created.GetProperty("status").GetString());
        Assert.StartsWith("oxford-shirt-", created.GetProperty("slug").GetString());
        Assert.Equal("6205", created.GetProperty("hsnCode").GetString());
        Assert.Equal("Slim", created.GetProperty("attributes").GetProperty("fit").GetString());
        var id = created.GetProperty("id").GetString();
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'product.created' AND entity_id = @id", ("id", id)));
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.outbox_messages WHERE type = 'ProductChanged' AND payload ->> 'productId' = @id", ("id", id)));
    }

    [Fact]
    public async Task The_same_title_twice_gets_a_numbered_slug_but_a_chosen_slug_must_be_free()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await Merchandiser(api);
        var title = Unique("Linen Shirt");

        var first = await Ok(await browser.PostAsync(Products, Shirt(title)), HttpStatusCode.Created);
        var second = await Ok(await browser.PostAsync(Products, Shirt(title)), HttpStatusCode.Created);

        Assert.Equal(first.GetProperty("slug").GetString() + "-2", second.GetProperty("slug").GetString());
        var taken = await Errors(await browser.PostAsync(Products, new { title = "x", slug = first.GetProperty("slug").GetString(), productType = "shirt", attributes = new { fit = "Slim", material = "Cotton" } }));
        Assert.True(taken.TryGetProperty("slug", out _));
    }

    [Theory]
    [InlineData("""{"productType":"shirt","attributes":{"fit":"Slim","material":"Cotton"}}""", "title")]
    [InlineData("""{"title":"T","productType":"spaceship"}""", "productType")]
    [InlineData("""{"title":"T","productType":"shirt","attributes":{"material":"Cotton"}}""", "attributes.fit")]
    [InlineData("""{"title":"T","productType":"shirt","attributes":{"fit":"Baggy","material":"Cotton"}}""", "attributes.fit")]
    [InlineData("""{"title":"T","productType":"shirt","attributes":{"fit":"Slim","material":"Cotton","colourway":"x"}}""", "attributes.colourway")]
    [InlineData("""{"title":"T","productType":"shirt","attributes":{"fit":"Slim","material":"Cotton"},"slug":"Not A Slug"}""", "slug")]
    [InlineData("""{"title":"T","productType":"shirt","attributes":{"fit":"Slim","material":"Cotton"},"tags":["Summer Sale"]}""", "tags")]
    [InlineData("""{"title":"T","productType":"shirt","attributes":{"fit":"Slim","material":"Cotton"},"hsnCode":"12"}""", "hsnCode")]
    [InlineData("""{"title":"T","productType":"shirt","attributes":{"fit":"Slim","material":"Cotton"},"brandId":"00000000-0000-0000-0000-000000000001"}""", "brandId")]
    [InlineData("""{"title":"T","productType":"shirt","attributes":{"fit":"Slim","material":"Cotton"},"categoryIds":["00000000-0000-0000-0000-000000000001"]}""", "categoryIds")]
    [InlineData("""{"title":"T","productType":"shirt","attributes":{"fit":"Slim","material":"Cotton"},"sizeChartId":"00000000-0000-0000-0000-000000000001"}""", "sizeChartId")]
    public async Task Bad_details_are_refused_with_the_field_named(string json, string field)
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await Merchandiser(api);

        var errors = await Errors(await browser.PostAsync(Products, json));

        Assert.True(errors.TryGetProperty(field, out _), $"no error for {field}: {errors}");
    }

    [Fact]
    public async Task Editing_replaces_the_details_and_categories_and_audits_before_and_after()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await Merchandiser(api);
        var created = await Ok(await browser.PostAsync(Products, Shirt(Unique("Poplin Shirt"))), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetString();
        var category = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString, "INSERT INTO catalog.categories (id, slug, name) VALUES (@id, @s, 'Formal')", ("id", category), ("s", $"formal-{category:N}"));

        var updated = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Products}/{id}", new
        {
            title = "Poplin Shirt Renamed",
            productType = "shirt",
            description = "Crisp **poplin**.",
            attributes = new { fit = "Regular", material = "Poplin", occasion = "Work" },
            categoryIds = new[] { category },
            tags = new[] { "formal", "Office" },
            modelInfo = "Model is 6'0\", wears M",
            seoTitle = "Poplin shirt",
        }));

        Assert.Equal("Poplin Shirt Renamed", updated.GetProperty("title").GetString());
        Assert.Equal(created.GetProperty("slug").GetString(), updated.GetProperty("slug").GetString()); // kept when not sent
        Assert.Equal(category, updated.GetProperty("categoryIds")[0].GetGuid());
        Assert.Equal(new[] { "formal", "office" }, updated.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        var audit = (await TestDb.QueryAsync(db.ConnectionString,
            "SELECT before ->> 'title', after ->> 'title' FROM platform.audit_log WHERE action = 'product.updated' AND entity_id = @id",
            r => (r.GetString(0), r.GetString(1)), ("id", id))).Single();
        Assert.Equal("Poplin Shirt Renamed", audit.Item2);
    }

    [Fact]
    public async Task Publishing_explains_everything_that_is_missing_then_works_once_it_is_there()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await Merchandiser(api);
        var created = await Ok(await browser.PostAsync(Products, Shirt(Unique("Draft Shirt"))), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var slug = created.GetProperty("slug").GetString();

        var refused = await Errors(await browser.PostAsync($"{Products}/{id}/publish"));
        var problems = refused.GetProperty("publish").EnumerateArray().Select(p => p.GetString()).ToList();
        Assert.Contains(problems, p => p!.Contains("ready photo"));
        Assert.Contains(problems, p => p!.Contains("price"));
        Assert.Contains(problems, p => p!.Contains("size chart"));
        Assert.Equal(HttpStatusCode.NotFound, (await api.NewBrowserClient().GetAsync($"/api/v1/catalog/products/{slug}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync($"{Products}/{id}/preview")).StatusCode); // drafts can be previewed

        await MakePublishableAsync(id);
        var published = await Ok(await browser.PostAsync($"{Products}/{id}/publish"));

        Assert.Equal("active", published.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, published.GetProperty("publishedAt").ValueKind);
        Assert.Equal(HttpStatusCode.OK, (await api.NewBrowserClient().GetAsync($"/api/v1/catalog/products/{slug}")).StatusCode);

        Assert.Equal("draft", (await Ok(await browser.PostAsync($"{Products}/{id}/unpublish"))).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await api.NewBrowserClient().GetAsync($"/api/v1/catalog/products/{slug}")).StatusCode);
        Assert.True((await Errors(await browser.PostAsync($"{Products}/{id}/unpublish"))).TryGetProperty("status", out _));
        Assert.Equal("archived", (await Ok(await browser.PostAsync($"{Products}/{id}/archive"))).GetProperty("status").GetString());
        Assert.Equal(3, await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM platform.audit_log WHERE entity_id = @id AND action IN ('product.published','product.unpublished','product.archived')", ("id", id.ToString())));
    }

    [Fact]
    public async Task Bulk_status_changes_succeed_or_fail_product_by_product()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await Merchandiser(api);
        var ready = (await Ok(await browser.PostAsync(Products, Shirt(Unique("Ready Shirt"))), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var notReady = (await Ok(await browser.PostAsync(Products, Shirt(Unique("Bare Shirt"))), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await MakePublishableAsync(ready);

        var results = (await Ok(await browser.PostAsync($"{Products}/bulk-status", new { ids = new[] { ready, notReady, Guid.NewGuid() }, action = "publish" })))
            .GetProperty("results").EnumerateArray().ToList();

        Assert.True(results[0].GetProperty("ok").GetBoolean());
        Assert.False(results[1].GetProperty("ok").GetBoolean());
        Assert.NotEmpty(results[1].GetProperty("problems").EnumerateArray());
        Assert.Equal("Product not found.", results[2].GetProperty("problems")[0].GetString());
        Assert.True((await Errors(await browser.PostAsync($"{Products}/bulk-status", new { ids = new[] { ready }, action = "explode" }))).TryGetProperty("action", out _));
    }

    [Fact]
    public async Task The_list_searches_title_and_SKU_filters_and_pages()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await Merchandiser(api);
        var marker = Guid.NewGuid().ToString("N")[..10];
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            ids.Add((await Ok(await browser.PostAsync(Products, Shirt($"Marker {marker} {i}")), HttpStatusCode.Created)).GetProperty("id").GetGuid());
        }

        await MakePublishableAsync(ids[0]);
        var sku = await TestDb.ScalarAsync<string>(db.ConnectionString, "SELECT sku FROM catalog.variants WHERE product_id = @p", ("p", ids[0]));

        var byTitle = await Ok(await browser.GetAsync($"{Products}?q={marker}"));
        Assert.Equal(3, byTitle.GetProperty("total").GetInt64());

        var bySku = await Ok(await browser.GetAsync($"{Products}?q={sku[..12]}"));
        Assert.Equal(ids[0], bySku.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal(129900, bySku.GetProperty("items")[0].GetProperty("priceFrom").GetInt64());

        // The exact slug finds the product too (bulk photo upload looks products up by the slug in the file name).
        var slug = await TestDb.ScalarAsync<string>(db.ConnectionString, "SELECT slug FROM catalog.products WHERE id = @p", ("p", ids[1]));
        var bySlug = await Ok(await browser.GetAsync($"{Products}?q={slug.ToUpperInvariant()}"));
        Assert.Contains(bySlug.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == ids[1]);

        var inStock = await Ok(await browser.GetAsync($"{Products}?q={marker}&stock=in"));
        Assert.Equal(1, inStock.GetProperty("total").GetInt64());

        var page1 = await Ok(await browser.GetAsync($"{Products}?q={marker}&limit=2"));
        var page2 = await Ok(await browser.GetAsync($"{Products}?q={marker}&limit=2&cursor={page1.GetProperty("nextCursor").GetString()}"));
        var seen = page1.GetProperty("items").EnumerateArray().Concat(page2.GetProperty("items").EnumerateArray()).Select(i => i.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(ids.Order(), seen.Order());
        Assert.Equal(JsonValueKind.Null, page2.GetProperty("nextCursor").ValueKind);

        Assert.True((await Errors(await browser.GetAsync($"{Products}?status=live"))).TryGetProperty("status", out _));
        Assert.True((await Errors(await browser.GetAsync($"{Products}?cursor=nonsense"))).TryGetProperty("cursor", out _));
    }

    [Theory]
    [InlineData(AdminRole.Support)]
    [InlineData(AdminRole.Fulfilment)]
    public async Task Roles_without_catalog_write_are_refused(AdminRole role)
    {
        await using var api = new AuthApi(db.ConnectionString);
        var merch = await Merchandiser(api);
        var id = (await Ok(await merch.PostAsync(Products, Shirt(Unique("Guarded Shirt"))), HttpStatusCode.Created)).GetProperty("id").GetString();
        var other = await Merchandiser(api, role);

        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(Products)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync(Products, Shirt("Nope"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.SendAsync(HttpMethod.Put, $"{Products}/{id}", Shirt("Nope"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync($"{Products}/{id}/publish")).StatusCode);
    }

    [Fact]
    public async Task An_unknown_product_is_a_404()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await Merchandiser(api);

        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"{Products}/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.SendAsync(HttpMethod.Put, $"{Products}/{Guid.NewGuid()}", Shirt("x"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.PostAsync($"{Products}/{Guid.NewGuid()}/publish")).StatusCode);
    }
}
