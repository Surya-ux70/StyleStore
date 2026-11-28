using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Catalog.Infrastructure;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;
using StyleStore.Platform;
using StyleStore.Platform.Jobs;

namespace StyleStore.IntegrationTests;

/// <summary>Catalog structure admin: categories and the tree, collections (manual and rules), brands, size charts, product types.</summary>
[Collection(PostgresCollection.Name)]
public class AdminStructureApiTests(PostgresFixture db)
{
    private const string Admin = "/api/v1/admin";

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

    private static string Token() => $"s{Guid.NewGuid():N}"[..10];

    /// <summary>One size row; a dictionary keeps the size name as written (anonymous objects are camel-cased).</summary>
    private static Dictionary<string, object> Sizes(string size, object row) => new() { [size] = row };

    private Task<long> AuditCountAsync(string action, string entityId) =>
        TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = @action AND entity_id = @id", ("action", action), ("id", entityId));

    private static async Task<Guid> CategoryAsync(Browser browser, string name, Guid? parentId = null) =>
        (await Ok(await browser.PostAsync($"{Admin}/categories", new { name, parentId }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    /// <summary>An active product (status set directly; publishing needs photos) with one variant at <paramref name="priceMinor"/>.</summary>
    private async Task<Guid> ActiveProductAsync(Browser browser, string title, string[]? tags = null, Guid[]? categoryIds = null, long priceMinor = 99900, int publishedDaysAgo = 0)
    {
        var product = await Ok(await browser.PostAsync($"{Admin}/products", new
        {
            title,
            productType = "shirt",
            attributes = new { fit = "Regular", material = "Cotton" },
            tags = tags ?? [],
            categoryIds = categoryIds ?? [],
        }), HttpStatusCode.Created);
        var id = product.GetProperty("id").GetGuid();
        var colour = (await Ok(await browser.PostAsync($"{Admin}/products/{id}/colours", new { name = "Black", swatchHex = "#000000" }), HttpStatusCode.Created))
            .GetProperty("colours")[0].GetProperty("id").GetGuid();
        await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/products/{id}/variants", new { variants = new[] { new { colourId = colour, size = "M", priceMinor, onHand = 3 } } }));
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE catalog.products SET status = 'active', published_at = now() - make_interval(days => @days) WHERE id = @id",
            ("id", id), ("days", publishedDaysAgo));
        return id;
    }

    private static List<(Guid Id, Guid? ParentId)> Flatten(JsonElement tree)
    {
        var all = new List<(Guid, Guid?)>();
        void Walk(JsonElement nodes)
        {
            foreach (var node in nodes.EnumerateArray())
            {
                all.Add((node.GetProperty("id").GetGuid(), node.GetProperty("parentId").ValueKind == JsonValueKind.Null ? null : node.GetProperty("parentId").GetGuid()));
                Walk(node.GetProperty("children"));
            }
        }

        Walk(tree);
        return all;
    }

    private static JsonElement? FindNode(JsonElement nodes, Guid id)
    {
        foreach (var node in nodes.EnumerateArray())
        {
            if (node.GetProperty("id").GetGuid() == id)
            {
                return node;
            }

            if (FindNode(node.GetProperty("children"), id) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    [Fact]
    public async Task Categories_form_a_tree_with_tidy_slugs_shared_with_collections_and_a_depth_limit()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();

        var topwear = await Ok(await browser.PostAsync($"{Admin}/categories", new { name = $"Topwear {token}" }), HttpStatusCode.Created);
        Assert.Equal($"topwear-{token}", topwear.GetProperty("slug").GetString());
        var top = topwear.GetProperty("id").GetGuid();
        var shirts = await CategoryAsync(browser, $"Shirts {token}", top);
        var formal = await CategoryAsync(browser, $"Formal {token}", shirts);

        var tree = await Ok(await browser.GetAsync($"{Admin}/categories"));
        var node = FindNode(tree, top)!.Value;
        Assert.Equal(shirts, node.GetProperty("children")[0].GetProperty("id").GetGuid());
        Assert.Equal(formal, node.GetProperty("children")[0].GetProperty("children")[0].GetProperty("id").GetGuid());
        Assert.Equal(0, node.GetProperty("productCount").GetInt32());

        Assert.True((await Errors(await browser.PostAsync($"{Admin}/categories", new { name = "Too deep", parentId = formal }))).TryGetProperty("parentId", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/categories", new { name = "Lost", parentId = Guid.NewGuid() }))).TryGetProperty("parentId", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/categories", new { name = $"Topwear {token}" }))).TryGetProperty("slug", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/categories", new { name = "" }))).TryGetProperty("name", out _));

        // Collections live at the same /collections/{slug} URLs, so they cannot take a category's slug (or the reverse).
        var clash = await Errors(await browser.PostAsync($"{Admin}/collections", new { title = "Clash", slug = $"shirts-{token}" }));
        Assert.Contains("category", clash.GetProperty("slug")[0].GetString(), StringComparison.Ordinal);

        var renamed = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/categories/{shirts}", new { name = $"Shirts & Overshirts {token}", slug = $"shirts-overshirts-{token}" }));
        Assert.Equal($"shirts-overshirts-{token}", renamed.GetProperty("slug").GetString());
        Assert.True((await Errors(await browser.SendAsync(HttpMethod.Put, $"{Admin}/categories/{shirts}", new { name = "X", imageKey = "p/not-a-real-photo.webp" }))).TryGetProperty("imageKey", out _));
        Assert.True((await Errors(await browser.SendAsync(HttpMethod.Put, $"{Admin}/categories/{shirts}", new { name = "X", parentId = formal }))).TryGetProperty("parentId", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"{Admin}/categories/{Guid.NewGuid()}")).StatusCode);

        Assert.Equal(1, await AuditCountAsync("category.created", top.ToString()));
        Assert.Equal(1, await AuditCountAsync("category.updated", shirts.ToString()));
        Assert.True(await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.outbox_messages WHERE type = 'CatalogStructureChanged'") >= 4);
    }

    [Fact]
    public async Task The_tree_is_saved_whole_and_refuses_cycles_too_deep_trees_and_missing_categories()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var a = await CategoryAsync(browser, $"A {token}");
        var b = await CategoryAsync(browser, $"B {token}");
        var c = await CategoryAsync(browser, $"C {token}", a);

        var others = Flatten(await Ok(await browser.GetAsync($"{Admin}/categories"))).Where(n => n.Id != a && n.Id != b && n.Id != c).ToList();
        object[] Nodes(params (Guid Id, Guid? ParentId)[] ours) => [.. others.Concat(ours).Select(n => new { id = n.Id, parentId = n.ParentId })];

        // B first, C moved from A to B, then A.
        var saved = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/categories/tree", new { nodes = Nodes((b, null), (c, b), (a, null)) }));
        Assert.Equal(c, FindNode(saved, b)!.Value.GetProperty("children")[0].GetProperty("id").GetGuid());
        Assert.Equal(0, FindNode(saved, a)!.Value.GetProperty("children").GetArrayLength());
        var roots = saved.EnumerateArray().Select(n => n.GetProperty("id").GetGuid()).ToList();
        Assert.True(roots.IndexOf(b) < roots.IndexOf(a));
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'category.tree_saved' AND after::text LIKE '%' || @c || '%'", ("c", c.ToString())));

        Assert.Contains("inside itself", (await Errors(await browser.SendAsync(HttpMethod.Put, $"{Admin}/categories/tree", new { nodes = Nodes((a, c), (c, a), (b, null)) })))
            .GetProperty("nodes")[0].GetString(), StringComparison.Ordinal);
        var d = await CategoryAsync(browser, $"D {token}");
        others = [.. others.Where(n => n.Id != d)];
        Assert.Contains("levels deep", (await Errors(await browser.SendAsync(HttpMethod.Put, $"{Admin}/categories/tree", new { nodes = Nodes((a, null), (b, a), (c, b), (d, c)) })))
            .GetProperty("nodes")[0].GetString(), StringComparison.Ordinal);
        Assert.True((await Errors(await browser.SendAsync(HttpMethod.Put, $"{Admin}/categories/tree", new { nodes = Nodes((a, null), (b, null), (c, null)) }))).TryGetProperty("nodes", out _));
    }

    [Fact]
    public async Task A_category_is_deleted_only_when_empty_and_unused_by_collection_rules()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var parent = await CategoryAsync(browser, $"Bottoms {token}");
        var child = await CategoryAsync(browser, $"Chinos {token}", parent);
        var product = await ActiveProductAsync(browser, $"Chino {token}", categoryIds: [child]);

        Assert.Contains("inside it", (await Errors(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/categories/{parent}"))).GetProperty("category")[0].GetString(), StringComparison.Ordinal);
        Assert.Contains("1 products", (await Errors(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/categories/{child}"))).GetProperty("category")[0].GetString(), StringComparison.Ordinal);
        Assert.Equal(1, FindNode(await Ok(await browser.GetAsync($"{Admin}/categories")), child)!.Value.GetProperty("productCount").GetInt32());

        await TestDb.ExecAsync(db.ConnectionString, "DELETE FROM catalog.product_categories WHERE product_id = @p", ("p", product));
        var collection = (await Ok(await browser.PostAsync($"{Admin}/collections", new { title = $"Chino edit {token}", isManual = false, rules = new { categoryIds = new[] { child } } }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        Assert.Contains("rules", (await Errors(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/categories/{child}"))).GetProperty("category")[0].GetString(), StringComparison.Ordinal);

        await Ok(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/collections/{collection}"));
        await Ok(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/categories/{child}"));
        await Ok(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/categories/{parent}"));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"{Admin}/categories/{child}")).StatusCode);
        Assert.Equal(1, await AuditCountAsync("category.deleted", child.ToString()));
        Assert.Equal(1, await AuditCountAsync("collection.deleted", collection.ToString()));
    }

    [Fact]
    public async Task A_manual_collection_keeps_the_hand_picked_order()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var first = await ActiveProductAsync(browser, $"First {token}");
        var second = await ActiveProductAsync(browser, $"Second {token}");
        var third = await ActiveProductAsync(browser, $"Third {token}");

        var created = await Ok(await browser.PostAsync($"{Admin}/collections", new { title = $"Editors pick {token}", productIds = new[] { second, first } }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        Assert.True(created.GetProperty("isManual").GetBoolean());
        Assert.Equal($"editors-pick-{token}", created.GetProperty("slug").GetString());
        Assert.Equal(new[] { second, first }, created.GetProperty("products").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()));

        var reordered = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/collections/{id}", new { title = $"Editors pick {token}", productIds = new[] { third, first, second } }));
        Assert.Equal(new[] { third, first, second }, reordered.GetProperty("products").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()));
        Assert.Equal(new[] { 1, 2, 3 }, reordered.GetProperty("products").EnumerateArray().Select(p => p.GetProperty("position").GetInt32()));

        // A rename without a list keeps the products.
        var renamed = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/collections/{id}", new { title = $"Weekend {token}", slug = $"weekend-{token}" }));
        Assert.Equal(3, renamed.GetProperty("productCount").GetInt32());

        var listed = await Ok(await browser.GetAsync($"{Admin}/collections"));
        Assert.Contains(listed.EnumerateArray(), c => c.GetProperty("id").GetGuid() == id && c.GetProperty("productCount").GetInt32() == 3);

        Assert.True((await Errors(await browser.PostAsync($"{Admin}/collections", new { title = "Ghosts", productIds = new[] { Guid.NewGuid() } }))).TryGetProperty("productIds", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/collections", new { title = "Mixed", productIds = new[] { first }, rules = new { tags = new[] { "x" } } }))).TryGetProperty("rules", out _));
        Assert.Equal(2, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'collection.updated' AND entity_id = @id", ("id", id.ToString())));
    }

    [Fact]
    public async Task Rule_collections_hold_what_their_rules_match_newest_first_and_follow_later_changes()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var tag = $"linen-{token}";
        var shirts = await CategoryAsync(browser, $"Shirts {token}");
        var linenShirts = await CategoryAsync(browser, $"Linen shirts {token}", shirts);

        var old = await ActiveProductAsync(browser, $"Old linen {token}", [tag], [linenShirts], 149900, publishedDaysAgo: 60);
        var cheap = await ActiveProductAsync(browser, $"Cheap linen {token}", [tag], [linenShirts], 49900, publishedDaysAgo: 2);
        var fresh = await ActiveProductAsync(browser, $"Fresh linen {token}", [tag], [shirts], 129900, publishedDaysAgo: 1);
        var untagged = await ActiveProductAsync(browser, $"Plain {token}", [], [linenShirts], 99900);

        var byTag = await Ok(await browser.PostAsync($"{Admin}/collections", new { title = $"Linen {token}", isManual = false, rules = new { tags = new[] { tag.ToUpperInvariant() } } }), HttpStatusCode.Created);
        Assert.False(byTag.GetProperty("isManual").GetBoolean());
        Assert.Equal(tag, byTag.GetProperty("rules").GetProperty("tags")[0].GetString());
        Assert.Equal(new[] { fresh, cheap, old }, byTag.GetProperty("products").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()));

        // Category rules include the categories below; every kind of rule must match.
        var narrow = await Ok(await browser.PostAsync($"{Admin}/collections", new
        {
            title = $"New linen under 1500 {token}",
            isManual = false,
            rules = new { categoryIds = new[] { shirts }, minPriceMinor = 100000, maxPriceMinor = 150000, newWithinDays = 30 },
        }), HttpStatusCode.Created);
        Assert.Equal(new[] { fresh }, narrow.GetProperty("products").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()));
        var allShirts = await Ok(await browser.PostAsync($"{Admin}/collections", new { title = $"All shirts {token}", isManual = false, rules = new { categoryIds = new[] { shirts } } }), HttpStatusCode.Created);
        Assert.Equal(4, allShirts.GetProperty("productCount").GetInt32());

        // The product gains the tag later: the RefreshCollections job (queued by ProductChanged, and hourly) picks it up.
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE catalog.products SET tags = ARRAY[@tag] WHERE id = @id", ("tag", tag), ("id", untagged));
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE catalog.products SET status = 'archived' WHERE id = @id", ("id", old));
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await ActivatorUtilities.CreateInstance<RefreshCollectionsHandler>(scope.ServiceProvider).HandleAsync(new JobContext(Guid.NewGuid(), "{}", 1), default);
        }

        var refreshed = await Ok(await browser.GetAsync($"{Admin}/collections/{byTag.GetProperty("id").GetGuid()}"));
        Assert.Equal(new[] { untagged, fresh, cheap }, refreshed.GetProperty("products").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()));
        Assert.True(await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.jobs WHERE type = 'RevalidatePages' AND payload::text LIKE '%catalog%'") > 0);

        // Switching to manual keeps the current products as the hand-picked list.
        var manual = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/collections/{byTag.GetProperty("id").GetGuid()}", new { title = $"Linen {token}", isManual = true }));
        Assert.True(manual.GetProperty("isManual").GetBoolean());
        Assert.Equal(JsonValueKind.Null, manual.GetProperty("rules").ValueKind);
        Assert.Equal(new[] { untagged, fresh, cheap }, manual.GetProperty("products").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()));
    }

    [Fact]
    public async Task A_refresh_leaves_collections_with_unreadable_or_empty_rules_alone()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();
        var product = await ActiveProductAsync(browser, $"Kept {token}");
        var ids = new Dictionary<string, Guid>();
        foreach (var (name, rules) in new[] { ("foreign", """{"tag":"new","minPrice":100}"""), ("empty", """{"tags":[],"categoryIds":null}"""), ("array", "[1,2]") })
        {
            ids[name] = Guid.NewGuid();
            await TestDb.ExecAsync(db.ConnectionString,
                "INSERT INTO catalog.collections (id, slug, title, rules, is_manual) VALUES (@id, @slug, @title, @rules::jsonb, false); INSERT INTO catalog.collection_products VALUES (@id, @product, 1);",
                ("id", ids[name]), ("slug", $"{name}-{token}"), ("title", name), ("rules", rules), ("product", product));
        }

        await using (var scope = api.Services.CreateAsyncScope())
        {
            await ActivatorUtilities.CreateInstance<RefreshCollectionsHandler>(scope.ServiceProvider).HandleAsync(new JobContext(Guid.NewGuid(), "{}", 1), default);
        }

        foreach (var id in ids.Values)
        {
            Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM catalog.collection_products WHERE collection_id = @id", ("id", id)));
            Assert.Equal(JsonValueKind.Null, (await Ok(await browser.GetAsync($"{Admin}/collections/{id}"))).GetProperty("rules").ValueKind);
            await TestDb.ExecAsync(db.ConnectionString, "DELETE FROM catalog.collection_products WHERE collection_id = @id; DELETE FROM catalog.collections WHERE id = @id;", ("id", id));
        }
    }

    [Fact]
    public async Task Rules_are_checked()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);

        async Task<JsonElement> Bad(object rules) => await Errors(await browser.PostAsync($"{Admin}/collections", new { title = "Bad", isManual = false, rules }));

        Assert.True((await Bad(new { })).TryGetProperty("rules", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/collections", new { title = "Bad", isManual = false }))).TryGetProperty("rules", out _));
        Assert.True((await Bad(new { tags = new[] { "not ok!" } })).TryGetProperty("rules.tags", out _));
        Assert.True((await Bad(new { minPriceMinor = 5000, maxPriceMinor = 1000 })).TryGetProperty("rules.maxPriceMinor", out _));
        Assert.True((await Bad(new { minPriceMinor = -1 })).TryGetProperty("rules.minPriceMinor", out _));
        Assert.True((await Bad(new { newWithinDays = 0 })).TryGetProperty("rules.newWithinDays", out _));
        Assert.True((await Bad(new { categoryIds = new[] { Guid.NewGuid() } })).TryGetProperty("rules.categoryIds", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/collections", new { title = "Bad", isManual = false, rules = new { newWithinDays = 7 }, productIds = Array.Empty<Guid>() }))).TryGetProperty("productIds", out _));
    }

    [Fact]
    public async Task Product_changes_queue_one_collection_refresh_and_the_worker_queues_it_hourly()
    {
        await using var api = new AuthApi(db.ConnectionString, s => s.AddJobRunner());
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var handler = scope.ServiceProvider.GetServices<IOutboxHandler>().Single(h => h.EventType == SharedEvents.ProductChanged);
            await handler.HandleAsync(Guid.NewGuid(), $$"""{"productId":"{{Guid.NewGuid()}}"}""", default);
            await handler.HandleAsync(Guid.NewGuid(), $$"""{"productId":"{{Guid.NewGuid()}}"}""", default);
        }

        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.jobs WHERE dedupe_key = 'collections:refresh' AND status = 'queued'"));

        var runner = api.Services.GetRequiredService<JobRunner>();
        await TestDb.ExecAsync(db.ConnectionString, "DELETE FROM platform.jobs WHERE dedupe_key LIKE 'recurring:%'");
        Assert.Equal(api.Services.GetServices<RecurringJob>().Count(), await runner.EnqueueRecurringAsync()); // RefreshCollections and ContentSchedule
        Assert.Equal(0, await runner.EnqueueRecurringAsync()); // none due again yet
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.jobs WHERE dedupe_key = 'recurring:RefreshCollections' AND type = 'RefreshCollections'"));
        await TestDb.ExecAsync(db.ConnectionString, "DELETE FROM platform.jobs WHERE dedupe_key LIKE 'recurring:%' OR dedupe_key = 'collections:refresh'");
    }

    [Fact]
    public async Task Brands_are_managed_and_a_brand_in_use_is_kept()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();

        var brand = await Ok(await browser.PostAsync($"{Admin}/brands", new { name = $"North Loom {token}", story = "  Woven in Kannur.  " }), HttpStatusCode.Created);
        var id = brand.GetProperty("id").GetGuid();
        Assert.Equal($"north-loom-{token}", brand.GetProperty("slug").GetString());
        Assert.Equal("Woven in Kannur.", brand.GetProperty("story").GetString());
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/brands", new { name = "Again", slug = $"north-loom-{token}" }))).TryGetProperty("slug", out _));

        var product = await Ok(await browser.PostAsync($"{Admin}/products", new { title = $"Loom shirt {token}", productType = "shirt", brandId = id, attributes = new { fit = "Regular", material = "Cotton" } }), HttpStatusCode.Created);
        var productId = product.GetProperty("id").GetString()!;
        var events = await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.outbox_messages WHERE type = 'ProductChanged' AND payload ->> 'productId' = @id", ("id", productId));

        var updated = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/brands/{id}", new { name = $"North Loom Co {token}", slug = $"north-loom-{token}" }));
        Assert.Equal(1, updated.GetProperty("productCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("story").ValueKind);
        Assert.Equal(events + 1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.outbox_messages WHERE type = 'ProductChanged' AND payload ->> 'productId' = @id", ("id", productId)));

        Assert.Contains("1 products", (await Errors(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/brands/{id}"))).GetProperty("brand")[0].GetString(), StringComparison.Ordinal);
        var unused = (await Ok(await browser.PostAsync($"{Admin}/brands", new { name = $"Gone {token}" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await Ok(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/brands/{unused}"));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"{Admin}/brands/{unused}")).StatusCode);
        Assert.Contains((await Ok(await browser.GetAsync($"{Admin}/brands"))).EnumerateArray(), b => b.GetProperty("id").GetGuid() == id);
        Assert.Equal(1, await AuditCountAsync("brand.updated", id.ToString()));
        Assert.Equal(1, await AuditCountAsync("brand.deleted", unused.ToString()));
    }

    [Fact]
    public async Task Size_charts_need_the_same_measurements_for_every_size()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();

        var chart = await Ok(await browser.PostAsync($"{Admin}/size-charts", new
        {
            name = $"Shirts {token}",
            measurements = new Dictionary<string, object> { ["S"] = new { chest_cm = 96, length_cm = 70.25 }, ["M"] = new { chest_cm = 102, length_cm = 72 } },
        }), HttpStatusCode.Created);
        var id = chart.GetProperty("id").GetGuid();
        Assert.Equal(102, chart.GetProperty("measurements").GetProperty("M").GetProperty("chest_cm").GetDecimal());
        Assert.Equal(70.2m, chart.GetProperty("measurements").GetProperty("S").GetProperty("length_cm").GetDecimal());

        var mismatch = await Errors(await browser.PostAsync($"{Admin}/size-charts", new
        {
            name = "Bad",
            measurements = new Dictionary<string, object> { ["S"] = new { chest_cm = 96 }, ["M"] = new { waist_cm = 80 } },
        }));
        Assert.True(mismatch.TryGetProperty("measurements.M", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/size-charts", new { name = "Bad", measurements = Sizes("S", new { chest_cm = -1 }) }))).TryGetProperty("measurements.S.chest_cm", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/size-charts", new { name = "Bad", measurements = Sizes("S", new Dictionary<string, int> { ["ChestCm"] = 90 }) }))).TryGetProperty("measurements.S.ChestCm", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/size-charts", new { name = "Bad" }))).TryGetProperty("measurements", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/size-charts", new { name = $"shirts {token}", measurements = Sizes("S", new { chest_cm = 90 }) }))).TryGetProperty("name", out _));

        var product = await Ok(await browser.PostAsync($"{Admin}/products", new { title = $"Charted {token}", productType = "shirt", sizeChartId = id, attributes = new { fit = "Regular", material = "Cotton" } }), HttpStatusCode.Created);
        const string Events = "SELECT count(*) FROM platform.outbox_messages WHERE type = 'ProductChanged' AND payload ->> 'productId' = @id";
        var productId = product.GetProperty("id").GetString()!;
        var before = await TestDb.ScalarAsync<long>(db.ConnectionString, Events, ("id", productId));
        var updated = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/size-charts/{id}", new { name = $"Shirts {token}", measurements = Sizes("L", new { chest_cm = 108 }) }));
        Assert.Equal(1, updated.GetProperty("productCount").GetInt32());
        Assert.Equal(before + 1, await TestDb.ScalarAsync<long>(db.ConnectionString, Events, ("id", productId)));
        Assert.Contains("1 products", (await Errors(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/size-charts/{id}"))).GetProperty("sizeChart")[0].GetString(), StringComparison.Ordinal);
        Assert.Equal(1, await AuditCountAsync("size_chart.updated", id.ToString()));
    }

    [Fact]
    public async Task Product_types_define_the_editor_form_and_a_type_in_use_keeps_its_slug()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = await SignedIn(api);
        var token = Token();

        var created = await Ok(await browser.PostAsync($"{Admin}/product-types", new
        {
            name = $"Polo {token}",
            sizes = new[] { "S", "M", "L" },
            requiresSizeChart = false,
            hsnCode = "6105",
            attributeSchema = new { fields = new object[] { new { key = "collar", label = "Collar", type = "select", options = new[] { "Classic", "Tipped" }, required = true }, new { key = "care", label = "Care", type = "text" } } },
        }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var slug = created.GetProperty("slug").GetString()!;
        Assert.Equal($"polo-{token}", slug);
        Assert.Equal("collar", created.GetProperty("attributeSchema").GetProperty("fields")[0].GetProperty("key").GetString());
        Assert.Empty(created.GetProperty("attributeSchema").GetProperty("fields")[1].GetProperty("options").EnumerateArray());

        // The product editor checks attributes against the new form.
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/products", new { title = $"Polo tee {token}", productType = slug, attributes = new { } }))).TryGetProperty("attributes.collar", out _));
        await Ok(await browser.PostAsync($"{Admin}/products", new { title = $"Polo tee {token}", productType = slug, attributes = new { collar = "Tipped" } }), HttpStatusCode.Created);

        var renamed = await Errors(await browser.SendAsync(HttpMethod.Put, $"{Admin}/product-types/{id}", new { slug = $"polo-shirt-{token}", name = "Polo", sizes = new[] { "M" } }));
        Assert.True(renamed.TryGetProperty("slug", out _));
        var updated = await Ok(await browser.SendAsync(HttpMethod.Put, $"{Admin}/product-types/{id}", new { slug, name = $"Polo shirt {token}", sizes = new[] { "S", "M", "L", "XL" }, requiresSizeChart = true, hsnCode = "6105" }));
        Assert.True(updated.GetProperty("requiresSizeChart").GetBoolean());
        Assert.Equal(1, updated.GetProperty("productCount").GetInt32());
        Assert.Contains("1 products", (await Errors(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/product-types/{id}"))).GetProperty("productType")[0].GetString(), StringComparison.Ordinal);

        var bad = await Errors(await browser.PostAsync($"{Admin}/product-types", new
        {
            name = "Bad",
            sizes = new[] { "S", "s" },
            hsnCode = "61",
            attributeSchema = new { fields = new object[] { new { key = "Fit", label = "", type = "radio" }, new { key = "fabric", label = "Fabric", type = "select" } } },
        }));
        Assert.True(bad.TryGetProperty("sizes", out _));
        Assert.True(bad.TryGetProperty("hsnCode", out _));
        Assert.True(bad.TryGetProperty("attributeSchema.fields[0].key", out _));
        Assert.True(bad.TryGetProperty("attributeSchema.fields[0].label", out _));
        Assert.True(bad.TryGetProperty("attributeSchema.fields[0].type", out _));
        Assert.True(bad.TryGetProperty("attributeSchema.fields[1].options", out _));
        Assert.True((await Errors(await browser.PostAsync($"{Admin}/product-types", new { name = "Shirt", slug = "shirt", sizes = new[] { "M" } }))).TryGetProperty("slug", out _));

        var spare = (await Ok(await browser.PostAsync($"{Admin}/product-types", new { name = $"Spare {token}", sizes = new[] { "One size" } }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await Ok(await browser.SendAsync(HttpMethod.Delete, $"{Admin}/product-types/{spare}"));
        Assert.Contains((await Ok(await browser.GetAsync($"{Admin}/product-types"))).EnumerateArray(), t => t.GetProperty("slug").GetString() == "shirt");
        Assert.Equal(1, await AuditCountAsync("product_type.deleted", spare.ToString()));
    }

    [Theory]
    [InlineData("categories")]
    [InlineData("collections")]
    [InlineData("brands")]
    [InlineData("size-charts")]
    [InlineData("product-types")]
    public async Task Catalog_structure_is_for_merchandisers_and_owners(string resource)
    {
        await using var api = new AuthApi(db.ConnectionString);
        foreach (var role in new[] { AdminRole.Support, AdminRole.Fulfilment })
        {
            var browser = await SignedIn(api, role);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync($"{Admin}/{resource}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync($"{Admin}/{resource}", new { name = "X", title = "X" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.SendAsync(HttpMethod.Put, $"{Admin}/{resource}/{Guid.NewGuid()}", new { name = "X" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.SendAsync(HttpMethod.Delete, $"{Admin}/{resource}/{Guid.NewGuid()}")).StatusCode);
        }

        var owner = await SignedIn(api, AdminRole.Owner);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"{Admin}/{resource}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"{Admin}/{resource}/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.NewBrowser().GetAsync($"{Admin}/{resource}")).StatusCode);
    }
}
