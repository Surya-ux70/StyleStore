using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Content.Infrastructure;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;

namespace StyleStore.IntegrationTests;

/// <summary>The page builder (draft, publish, schedule, preview), the public pages and navigation, and the menu editor.</summary>
[Collection(PostgresCollection.Name)]
public class AdminContentApiTests(PostgresFixture db)
{
    private const string Admin = "/api/v1/admin";
    private const string Public = "/api/v1/content";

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

    private static string Token() => $"c{Guid.NewGuid():N}"[..10];

    /// <summary>A processed banner photo; returns one of its keys, as the media library would offer it.</summary>
    private async Task<string> PhotoAsync(string token, string size = "large")
    {
        var key = $"banner/{token}{Guid.NewGuid():N}"[..30] + $"-{size}.webp";
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.media (id, purpose, kind, original_key, status, variant_keys) VALUES (gen_random_uuid(), 'banner', 'lookbook', 'o/k', 'ready', jsonb_build_object(@size, jsonb_build_object('webp', @key)))",
            ("size", size), ("key", key));
        return key;
    }

    /// <summary>A category and a manual collection, each holding one active product, so the store shows them.</summary>
    private async Task<(Guid Category, string CategorySlug, Guid Collection, string CollectionSlug)> CatalogAsync(Browser browser, string token)
    {
        var category = await Ok(await browser.PostAsync($"{Admin}/categories", new { name = $"Shirts {token}" }), HttpStatusCode.Created);
        var categoryId = category.GetProperty("id").GetGuid();
        var product = await Ok(await browser.PostAsync($"{Admin}/products", new { title = $"Tee {token}", productType = "shirt", categoryIds = new[] { categoryId }, attributes = new { fit = "Regular", material = "Cotton" } }), HttpStatusCode.Created);
        var productId = product.GetProperty("id").GetGuid();
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE catalog.products SET status = 'active', published_at = now() WHERE id = @id", ("id", productId));
        var collection = await Ok(await browser.PostAsync($"{Admin}/collections", new { title = $"New drops {token}", productIds = new[] { productId } }), HttpStatusCode.Created);
        return (categoryId, category.GetProperty("slug").GetString()!, collection.GetProperty("id").GetGuid(), collection.GetProperty("slug").GetString()!);
    }

    private async Task<string> NewPageAsync(Browser browser, string token)
    {
        var key = $"sale-{token}";
        await Ok(await browser.PostAsync($"{Admin}/pages", new { key, title = $"Sale {token}" }), HttpStatusCode.Created);
        return key;
    }

    [Fact]
    public async Task A_page_is_drafted_then_published_with_every_block_type_and_references_resolved()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var (category, categorySlug, collection, collectionSlug) = await CatalogAsync(browser, token);
        var desktop = await PhotoAsync(token);
        var mobile = await PhotoAsync(token, "medium");
        var key = await NewPageAsync(browser, token);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"{Public}/pages/{key}")).StatusCode);

        object[] blocks =
        [
            new { type = "hero", data = new { slides = new[] { new { desktopImageKey = desktop, mobileImageKey = mobile, alt = "Linen on a beach", headline = " Summer linen ", href = "/collections/new" } } } },
            new { type = "category_tiles", data = new { title = "Shop by category", categoryIds = new[] { category } } },
            new { type = "product_rail", data = new { title = "New drops", collectionId = collection, limit = 8 } },
            new { type = "looks_rail", data = new { title = "Shop the look" } },
            new { type = "offer_strip", data = new { text = "Flat 20% off this weekend", href = "https://example.com/offer" } },
            new { type = "image_grid", data = new { columns = 3, items = new[] { new { imageKey = desktop, alt = "Grid photo", caption = "Weekend" } } } },
        ];
        var draft = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/pages/{key}", new { title = $"Big sale {token}", blocks }));
        Assert.True(draft.GetProperty("hasUnpublishedChanges").GetBoolean());
        Assert.Equal(6, draft.GetProperty("draftBlocks").GetArrayLength());
        Assert.Equal("Summer linen", draft.GetProperty("draftBlocks")[0].GetProperty("data").GetProperty("slides")[0].GetProperty("headline").GetString());
        Assert.Equal(6, draft.GetProperty("draftBlocks")[3].GetProperty("data").GetProperty("limit").GetInt32()); // default
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"{Public}/pages/{key}")).StatusCode); // drafts are not public

        var published = await Ok(await browser.PostAsync($"{Admin}/pages/{key}/publish"));
        Assert.False(published.GetProperty("hasUnpublishedChanges").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, published.GetProperty("publishedAt").ValueKind);

        var page = await Ok(await api.NewBrowser().GetAsync($"{Public}/pages/{key}"));
        Assert.Equal($"Big sale {token}", page.GetProperty("title").GetString());
        var types = page.GetProperty("blocks").EnumerateArray().Select(b => b.GetProperty("type").GetString()).ToArray();
        Assert.Equal(new[] { "hero", "category_tiles", "product_rail", "looks_rail", "offer_strip", "image_grid" }, types);
        var tiles = page.GetProperty("blocks")[1].GetProperty("data").GetProperty("tiles");
        Assert.Equal(categorySlug, tiles[0].GetProperty("slug").GetString());
        Assert.Equal($"/collections/{categorySlug}", tiles[0].GetProperty("href").GetString());
        var rail = page.GetProperty("blocks")[2].GetProperty("data");
        Assert.Equal(collectionSlug, rail.GetProperty("collection").GetProperty("slug").GetString());
        Assert.Equal(8, rail.GetProperty("limit").GetInt32());

        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'page.published' AND entity_id = @key", ("key", key)));
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.outbox_messages WHERE type = 'ContentChanged' AND payload::text LIKE '%page:' || @key || '%'", ("key", key)));

        // A later draft does not change what the store shows until it is published.
        await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/pages/{key}", new { title = $"Big sale {token}", blocks = Array.Empty<object>() }));
        Assert.Equal(6, (await Ok(await api.NewBrowser().GetAsync($"{Public}/pages/{key}"))).GetProperty("blocks").GetArrayLength());
        var listed = (await Ok(await browser.GetAsync($"{Admin}/pages"))).EnumerateArray().ToList();
        Assert.Equal("home", listed[0].GetProperty("key").GetString());
        Assert.True(listed.Single(p => p.GetProperty("key").GetString() == key).GetProperty("hasUnpublishedChanges").GetBoolean());
    }

    [Fact]
    public async Task Blocks_are_checked_field_by_field()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var key = await NewPageAsync(browser, token);
        var photo = await PhotoAsync(token);

        async Task<JsonElement> Bad(params object[] blocks) => await Errors(await browser.SendAsync(HttpMethod.Put, $"{Admin}/pages/{key}", new { title = "T", blocks }));

        Assert.True((await Bad(new { type = "carousel", data = new { } })).TryGetProperty("blocks[0].type", out _));
        var hero = await Bad(new { type = "hero", data = new { slides = new[] { new { desktopImageKey = "banner/nope.webp", alt = "", href = "javascript:alert(1)" } } } });
        Assert.True(hero.TryGetProperty("blocks[0].data.slides[0].desktopImageKey", out _));
        Assert.True(hero.TryGetProperty("blocks[0].data.slides[0].mobileImageKey", out _));
        Assert.True(hero.TryGetProperty("blocks[0].data.slides[0].alt", out _));
        Assert.True(hero.TryGetProperty("blocks[0].data.slides[0].href", out _));
        Assert.True((await Bad(new { type = "offer_strip", data = new { text = "Hi", href = "//evil.example" } })).TryGetProperty("blocks[0].data.href", out _));
        Assert.True((await Bad(new { type = "hero", data = new { slides = Enumerable.Repeat(new { desktopImageKey = photo, mobileImageKey = photo, alt = "a", href = "/" }, 6).ToArray() } })).TryGetProperty("blocks[0].data.slides", out _));
        Assert.True((await Bad(new { type = "category_tiles", data = new { categoryIds = new[] { Guid.NewGuid() } } })).TryGetProperty("blocks[0].data.categoryIds[0]", out _));
        Assert.True((await Bad(new { type = "product_rail", data = new { title = "Rail", collectionId = Guid.NewGuid() } })).TryGetProperty("blocks[0].data.collectionId", out _));
        Assert.True((await Bad(new { type = "product_rail", data = new { title = "Rail", limit = 100 } })).TryGetProperty("blocks[0].data.limit", out _));
        Assert.True((await Bad(new { type = "image_grid", data = new { columns = 5, items = new[] { new { imageKey = photo, alt = "a" } } } })).TryGetProperty("blocks[0].data.columns", out _));
        Assert.True((await Bad(new { type = "offer_strip", data = new { text = "Sale" }, startsAt = "2026-12-02T00:00:00Z", endsAt = "2026-12-01T00:00:00Z" })).TryGetProperty("blocks[0].endsAt", out _));
        Assert.True((await Bad(new { type = "offer_strip", data = new { text = "Sale" }, startsAt = "next friday" })).TryGetProperty("blocks[0].startsAt", out _));
        Assert.True((await Bad(new { type = "text", data = new { title = "Policy" } })).TryGetProperty("blocks[0].data.markdown", out _));
        Assert.True((await Bad(new { type = "text", data = new { markdown = new string('a', 20_001) } })).TryGetProperty("blocks[0].data.markdown", out _));
        Assert.True((await Bad(new { type = "text", data = new { title = new string('t', 81), markdown = "Hi" } })).TryGetProperty("blocks[0].data.title", out _));
        var id = Guid.NewGuid();
        Assert.True((await Bad(new { id, type = "offer_strip", data = new { text = "A" } }, new { id, type = "offer_strip", data = new { text = "B" } })).TryGetProperty("blocks", out _));
        Assert.True((await Errors(await browser.SendAsync(HttpMethod.Put, $"{Admin}/pages/{key}", new { title = "T" }))).TryGetProperty("blocks", out _));
        Assert.True((await Errors(await browser.SendAsync(HttpMethod.Put, $"{Admin}/pages/{key}", new { title = "", blocks = Array.Empty<object>() }))).TryGetProperty("title", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.SendAsync(HttpMethod.Put, $"{Admin}/pages/missing-{token}", new { title = "T", blocks = Array.Empty<object>() })).StatusCode);
    }

    [Fact]
    public async Task Scheduled_blocks_show_only_in_their_window_and_the_worker_refreshes_the_page_when_one_starts()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var key = await NewPageAsync(browser, token);
        var now = api.Clock.UtcNow;

        await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/pages/{key}", new
        {
            title = "Sale",
            blocks = new object[]
            {
                new { type = "offer_strip", data = new { text = "Always" } },
                new { type = "offer_strip", data = new { text = "Weekend only" }, startsAt = now.AddHours(2), endsAt = now.AddHours(50) },
                new { type = "offer_strip", data = new { text = "Ended" }, endsAt = now.AddMinutes(-1) },
            },
        }));
        await Ok(await browser.PostAsync($"{Admin}/pages/{key}/publish"));

        static string[] Texts(JsonElement page) => [.. page.GetProperty("blocks").EnumerateArray().Select(b => b.GetProperty("data").GetProperty("text").GetString()!)];
        Assert.Equal(new[] { "Always" }, Texts(await Ok(await api.NewBrowser().GetAsync($"{Public}/pages/{key}"))));
        var at = Uri.EscapeDataString(now.AddHours(3).ToString("O"));
        Assert.Equal(new[] { "Always", "Weekend only" }, Texts(await Ok(await browser.GetAsync($"{Admin}/pages/{key}/preview?at={at}"))));
        Assert.Equal(now.AddHours(2).ToUnixTimeSeconds(), (await TestDb.ScalarAsync<DateTime>(db.ConnectionString, "SELECT next_change_at FROM content.pages WHERE key = @key", ("key", key))).ToUnixTimeSecondsUtc());

        // Two hours later the worker's ContentSchedule job revalidates the page and moves on to the next boundary.
        api.Clock.Advance(TimeSpan.FromHours(2) + TimeSpan.FromSeconds(1));
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await ActivatorUtilities.CreateInstance<ContentScheduleHandler>(scope.ServiceProvider).HandleAsync(new JobContext(Guid.NewGuid(), "{}", 1), default);
        }

        Assert.Equal(new[] { "Always", "Weekend only" }, Texts(await Ok(await api.NewBrowser().GetAsync($"{Public}/pages/{key}"))));
        Assert.Equal(now.AddHours(50).ToUnixTimeSeconds(), (await TestDb.ScalarAsync<DateTime>(db.ConnectionString, "SELECT next_change_at FROM content.pages WHERE key = @key", ("key", key))).ToUnixTimeSecondsUtc());
        Assert.Equal(2, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.outbox_messages WHERE type = 'ContentChanged' AND payload::text LIKE '%page:' || @key || '%'", ("key", key)));
    }

    [Fact]
    public async Task A_text_block_keeps_its_markdown_and_the_policy_pages_start_as_drafts()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var key = await NewPageAsync(browser, Token());
        const string markdown = "## Returns\n\n- Within **7 days**\n- [Start a return](/account)";

        await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/pages/{key}", new { title = "Returns", blocks = new object[] { new { type = "text", data = new { title = " Our promise ", markdown } } } }));
        await Ok(await browser.PostAsync($"{Admin}/pages/{key}/publish"));

        var block = (await Ok(await api.NewBrowser().GetAsync($"{Public}/pages/{key}"))).GetProperty("blocks")[0];
        Assert.Equal("text", block.GetProperty("type").GetString());
        Assert.Equal("Our promise", block.GetProperty("data").GetProperty("title").GetString());
        Assert.Equal(markdown, block.GetProperty("data").GetProperty("markdown").GetString());

        foreach (var policy in new[] { "about", "contact", "shipping-policy", "returns-policy", "privacy-policy", "terms" })
        {
            var page = await Ok(await browser.GetAsync($"{Admin}/pages/{policy}"));
            Assert.Equal(JsonValueKind.Null, page.GetProperty("publishedAt").ValueKind);
            Assert.Equal("text", page.GetProperty("draftBlocks")[0].GetProperty("type").GetString());
            Assert.StartsWith("## ", page.GetProperty("draftBlocks")[0].GetProperty("data").GetProperty("markdown").GetString());
            Assert.Equal(HttpStatusCode.NotFound, (await api.NewBrowser().GetAsync($"{Public}/pages/{policy}")).StatusCode);
        }
    }

    [Fact]
    public async Task Pages_are_created_and_deleted_but_home_stays()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var key = await NewPageAsync(browser, token);

        Assert.True((await Errors(await browser.PostAsync($"{Admin}/pages", new { key, title = "Again" }))).TryGetProperty("key", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/pages", new { key = "navigation", title = "Nav" }))).TryGetProperty("key", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/pages", new { key = "Big Sale!", title = "Sale" }))).TryGetProperty("key", out _));
        Assert.Contains("cannot be deleted", (await Errors(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/pages/home"))).GetProperty("key")[0].GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"{Admin}/pages/navigation")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.NewBrowser().GetAsync($"{Public}/pages/navigation")).StatusCode);

        await Ok(await browser.PostAsync($"{Admin}/pages/{key}/publish"));
        Assert.Equal(HttpStatusCode.OK, (await api.NewBrowser().GetAsync($"{Public}/pages/{key}")).StatusCode);
        await Ok(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/pages/{key}"));
        Assert.Equal(HttpStatusCode.NotFound, (await api.NewBrowser().GetAsync($"{Public}/pages/{key}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"{Admin}/pages/{key}")).StatusCode);
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'page.deleted' AND entity_id = @key", ("key", key)));
    }

    [Fact]
    public async Task What_a_page_uses_cannot_be_deleted_and_publishing_checks_the_draft_again()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var (category, _, collection, _) = await CatalogAsync(browser, token);
        var key = await NewPageAsync(browser, token);
        await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/pages/{key}", new
        {
            title = "Sale",
            blocks = new object[]
            {
                new { type = "category_tiles", data = new { categoryIds = new[] { category } } },
                new { type = "product_rail", data = new { title = "Rail", collectionId = collection } },
            },
        }));

        Assert.Contains($"the page {key}", (await Errors(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/collections/{collection}"))).GetProperty("collection")[0].GetString(), StringComparison.Ordinal);

        // Something removed behind the editor's back (here straight in the database) is caught at publish.
        await TestDb.ExecAsync(db.ConnectionString, "DELETE FROM catalog.collection_products WHERE collection_id = @id; DELETE FROM catalog.collections WHERE id = @id;", ("id", collection));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/pages/{key}/publish"))).TryGetProperty("blocks[1].data.collectionId", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await api.NewBrowser().GetAsync($"{Public}/pages/{key}")).StatusCode);
    }

    [Fact]
    public async Task The_menu_and_offer_strip_are_edited_and_reach_the_store()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var (category, categorySlug, collection, collectionSlug) = await CatalogAsync(browser, token);
        var empty = (await Ok(await browser.PostAsync($"{Admin}/categories", new { name = $"Coming soon {token}" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        try
        {
            var saved = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/navigation", new
            {
                menu = new object[]
                {
                    new { type = "collection", id = collection },
                    new { type = "category", id = category },
                    new { type = "link", label = " Track order ", href = "/track" },
                    new { type = "category", id = empty }, // no products yet: saved, but the store leaves it out
                },
                offers = new[] { new { text = "Free shipping above ₹999", href = (string?)"/collections/new" }, new { text = "COD available", href = (string?)null } },
            }));
            Assert.Equal(4, saved.GetProperty("menu").GetArrayLength());
            Assert.Equal("Track order", saved.GetProperty("menu")[2].GetProperty("label").GetString());

            var navigation = await Ok(await api.NewBrowser().GetAsync($"{Public}/navigation"));
            var menu = navigation.GetProperty("menu").EnumerateArray().ToList();
            Assert.Equal(new[] { collectionSlug, categorySlug, null }, menu.Select(m => m.GetProperty("slug").GetString()));
            Assert.Equal(new[] { "collection", "category", "link" }, menu.Select(m => m.GetProperty("type").GetString()));
            Assert.Equal("/track", menu[2].GetProperty("href").GetString());
            Assert.Equal("Free shipping above ₹999", navigation.GetProperty("offers")[0].GetProperty("text").GetString());
            Assert.Equal(JsonValueKind.Null, navigation.GetProperty("offers")[1].GetProperty("href").ValueKind);

            Assert.Contains("navigation menu", (await Errors(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/categories/{empty}"))).GetProperty("category")[0].GetString(), StringComparison.Ordinal);
            Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'navigation.saved' AND after::text LIKE '%' || @id || '%'", ("id", collection.ToString())));

            var bad = await Errors(await browser.SendAsync(HttpMethod.Put, $"{Admin}/navigation", new
            {
                menu = new object[] { new { type = "category", id = Guid.NewGuid() }, new { type = "link", label = "", href = "ftp://x" }, new { type = "page" } },
                offers = Enumerable.Repeat(new { text = "x" }, 6).ToArray(),
            }));
            Assert.True(bad.TryGetProperty("menu[0].id", out _));
            Assert.True(bad.TryGetProperty("menu[1].label", out _));
            Assert.True(bad.TryGetProperty("menu[1].href", out _));
            Assert.True(bad.TryGetProperty("menu[2].type", out _));
            Assert.True(bad.TryGetProperty("offers", out _));
        }
        finally
        {
            // Back to the automatic menu (category tree, then collections) for the other tests.
            var automatic = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/navigation", new { menu = (object?)null, offers = Array.Empty<object>() }));
            Assert.Equal(JsonValueKind.Null, automatic.GetProperty("menu").ValueKind);
        }

        var menuAgain = (await Ok(await api.NewBrowser().GetAsync($"{Public}/navigation"))).GetProperty("menu").EnumerateArray().ToList();
        Assert.Contains(menuAgain, m => m.GetProperty("slug").GetString() == categorySlug);
        Assert.True(menuAgain.FindIndex(m => m.GetProperty("type").GetString() == "collection") > menuAgain.FindIndex(m => m.GetProperty("type").GetString() == "category"));
    }

    [Fact]
    public async Task Content_changes_revalidate_the_store_and_drop_cached_responses()
    {
        await using var api = new AuthApi(db.ConnectionString);
        await using var scope = api.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetServices<IOutboxHandler>().Single(h => h.EventType == ContentChangedHandler.Type);

        await handler.HandleAsync(Guid.NewGuid(), """{"tags":["home","page:home"]}""", default);

        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM platform.jobs WHERE type = 'RevalidatePages' AND dedupe_key = 'reval:home,page:home' AND payload -> 'tags' = '[\"home\",\"page:home\"]'::jsonb"));
        Assert.Equal(new[] { "navigation" }, ContentChangedHandler.TagsFor("navigation"));
        Assert.Equal(new[] { "page:diwali" }, ContentChangedHandler.TagsFor("diwali"));
        await TestDb.ExecAsync(db.ConnectionString, "DELETE FROM platform.jobs WHERE dedupe_key = 'reval:home,page:home'");
    }

    [Fact]
    public async Task Content_is_for_merchandisers_and_owners()
    {
        await using var api = new AuthApi(db.ConnectionString);
        foreach (var role in new[] { AdminRole.Support, AdminRole.Fulfilment })
        {
            var browser = await SignedIn(api, role);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync($"{Admin}/pages")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync($"{Admin}/pages", new { key = "x", title = "X" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync($"{Admin}/pages/home")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync($"{Admin}/pages/home/preview")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.SendAsync(HttpMethod.Put, $"{Admin}/pages/home", new { title = "X", blocks = Array.Empty<object>() })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync($"{Admin}/pages/home/publish")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.SendAsync(HttpMethod.Delete, $"{Admin}/pages/x")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync($"{Admin}/navigation")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.SendAsync(HttpMethod.Put, $"{Admin}/navigation", new { offers = Array.Empty<object>() })).StatusCode);
        }

        var owner = await SignedIn(api, AdminRole.Owner);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"{Admin}/pages/home")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"{Admin}/navigation")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.NewBrowser().GetAsync($"{Admin}/pages")).StatusCode);
    }
}

internal static class DateTimeTestExtensions
{
    public static long ToUnixTimeSecondsUtc(this DateTime value) => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)).ToUnixTimeSeconds();
}
