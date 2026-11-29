using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Api.Seeding;
using StyleStore.Inventory.Alerts;
using StyleStore.Persistence;

namespace StyleStore.IntegrationTests;

/// <summary>
/// /api/v1/account/wishlist (GET, POST, DELETE) and /api/v1/account/stock-alerts (POST), plus the NotifyBackInStock job
/// that emails customers when a size they wanted can be bought again.
/// </summary>
public class AccountWishlistAndAlertsTests
{
    private static string NewPhone() => "9" + Random.Shared.NextInt64(100_000_000, 999_999_999);

    /// <summary>A seeded database with the sign-in API (fake SMS) on top.</summary>
    private sealed class Store : IAsyncDisposable
    {
        private readonly TempDatabase _database;

        private Store(TempDatabase database)
        {
            _database = database;
            Api = new AuthApi(database.ConnectionString);
        }

        public AuthApi Api { get; }

        public string ConnectionString => _database.ConnectionString;

        public static async Task<Store> CreateAsync()
        {
            var database = await TempDatabase.CreateAsync();
            var code = await SeedCommand.TryRunAsync(
                ["seed", "--connection", database.ConnectionString], new StringWriter(), new StringWriter(), environmentName: "Development");
            Assert.Equal(0, code);
            return new Store(database);
        }

        public async Task<Browser> SignedInAsync(string? email = null)
        {
            var browser = Api.NewBrowser();
            await browser.SignInAsync(NewPhone());
            if (email is not null)
            {
                var patch = await browser.PatchAsync("/api/v1/me", new { email });
                Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
            }

            return browser;
        }

        public Task<T> Scalar<T>(string sql, params (string Name, object? Value)[] parameters) => TestDb.ScalarAsync<T>(ConnectionString, sql, parameters);

        public Task<int> Exec(string sql, params (string Name, object? Value)[] parameters) => TestDb.ExecAsync(ConnectionString, sql, parameters);

        public Task<Guid> ActiveProduct(int offset = 0) =>
            Scalar<Guid>("SELECT id FROM catalog.products WHERE status = 'active' ORDER BY slug OFFSET @o LIMIT 1", ("o", offset));

        /// <summary>A sellable variant with nothing left to sell.</summary>
        public async Task<Guid> SoldOutVariant(int offset = 0)
        {
            var id = await Scalar<Guid>(
                """
                SELECT v.id FROM catalog.variants v JOIN catalog.products p ON p.id = v.product_id AND p.status = 'active'
                 WHERE v.is_active ORDER BY v.sku OFFSET @o LIMIT 1
                """, ("o", offset));
            await Exec("UPDATE inventory.stock SET on_hand = 0, reserved = 0 WHERE variant_id = @id", ("id", id));
            return id;
        }

        public async Task RunAlertJob()
        {
            using var scope = Api.Services.CreateScope();
            await ActivatorUtilities.CreateInstance<NotifyBackInStockHandler>(scope.ServiceProvider).HandleAsync(new JobContext(Guid.NewGuid(), "{}", 1), default);
        }

        public Task<List<(string To, string Subject, string Text)>> Emails() =>
            TestDb.QueryAsync(ConnectionString,
                "SELECT payload ->> 'to', payload ->> 'subject', payload ->> 'text' FROM platform.outbox_messages WHERE type = 'SendEmail' ORDER BY occurred_at",
                r => (r.GetString(0), r.GetString(1), r.GetString(2)));

        public async ValueTask DisposeAsync()
        {
            await Api.DisposeAsync();
            await _database.DisposeAsync();
        }
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response) => await Browser.ReadAsync(response);

    // ---------- wishlist ----------

    [Fact]
    public async Task Without_a_session_the_wishlist_is_401()
    {
        await using var store = await Store.CreateAsync();
        var browser = store.Api.NewBrowser();
        var product = await store.ActiveProduct();

        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/account/wishlist")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync("/api/v1/account/wishlist", new { productId = product })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.SendAsync(HttpMethod.Delete, $"/api/v1/account/wishlist/{product}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync("/api/v1/account/stock-alerts", new { variantId = Guid.NewGuid() })).StatusCode);
    }

    [Fact]
    public async Task Adding_a_product_lists_it_with_its_card_and_adding_again_changes_nothing()
    {
        await using var store = await Store.CreateAsync();
        var browser = await store.SignedInAsync();
        var product = await store.ActiveProduct();

        var added = await browser.PostAsync("/api/v1/account/wishlist", new { productId = product });
        var again = await browser.PostAsync("/api/v1/account/wishlist", new { productId = product });
        var list = await browser.GetAsync("/api/v1/account/wishlist");

        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal((await Read(added)).GetProperty("addedAt").GetDateTimeOffset(), (await Read(again)).GetProperty("addedAt").GetDateTimeOffset());
        Assert.Equal("no-store", list.Headers.CacheControl?.ToString());
        var item = (await Read(list)).GetProperty("items").EnumerateArray().Single();
        Assert.Equal(product, item.GetProperty("productId").GetGuid());
        var card = item.GetProperty("product");
        Assert.Equal(product, card.GetProperty("id").GetGuid());
        Assert.False(string.IsNullOrEmpty(card.GetProperty("slug").GetString()));
        Assert.True(card.GetProperty("priceMinor").GetInt64() > 0);
        Assert.Equal(1L, await store.Scalar<long>("SELECT count(*) FROM identity.wishlist_items"));
    }

    [Fact]
    public async Task The_newest_saved_product_comes_first_and_each_customer_sees_only_their_own()
    {
        await using var store = await Store.CreateAsync();
        var asha = await store.SignedInAsync();
        var ravi = await store.SignedInAsync();
        var first = await store.ActiveProduct(0);
        var second = await store.ActiveProduct(1);

        await asha.PostAsync("/api/v1/account/wishlist", new { productId = first });
        store.Api.Clock.Advance(TimeSpan.FromSeconds(1));
        await asha.PostAsync("/api/v1/account/wishlist", new { productId = second });

        var ashas = (await Read(await asha.GetAsync("/api/v1/account/wishlist"))).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid()).ToList();
        var ravis = (await Read(await ravi.GetAsync("/api/v1/account/wishlist"))).GetProperty("items");
        Assert.Equal(new[] { second, first }, ashas);
        Assert.Empty(ravis.EnumerateArray());
    }

    [Fact]
    public async Task Removing_is_204_and_removing_again_is_still_204()
    {
        await using var store = await Store.CreateAsync();
        var browser = await store.SignedInAsync();
        var product = await store.ActiveProduct();
        await browser.PostAsync("/api/v1/account/wishlist", new { productId = product });

        var removed = await browser.SendAsync(HttpMethod.Delete, $"/api/v1/account/wishlist/{product}");
        var again = await browser.SendAsync(HttpMethod.Delete, $"/api/v1/account/wishlist/{product}");

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Empty((await Read(await browser.GetAsync("/api/v1/account/wishlist"))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_saved_product_that_stops_being_sold_stays_listed_without_a_card()
    {
        await using var store = await Store.CreateAsync();
        var browser = await store.SignedInAsync();
        var product = await store.ActiveProduct();
        await browser.PostAsync("/api/v1/account/wishlist", new { productId = product });
        await store.Exec("UPDATE catalog.products SET status = 'archived' WHERE id = @id", ("id", product));

        var item = (await Read(await browser.GetAsync("/api/v1/account/wishlist"))).GetProperty("items").EnumerateArray().Single();

        Assert.Equal(product, item.GetProperty("productId").GetGuid());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("product").ValueKind);
    }

    [Fact]
    public async Task Unknown_or_unpublished_products_are_404_and_a_missing_id_is_a_validation_problem()
    {
        await using var store = await Store.CreateAsync();
        var browser = await store.SignedInAsync();
        var draft = await store.ActiveProduct();
        await store.Exec("UPDATE catalog.products SET status = 'draft' WHERE id = @id", ("id", draft));

        var unknown = await browser.PostAsync("/api/v1/account/wishlist", new { productId = Guid.NewGuid() });
        var unpublished = await browser.PostAsync("/api/v1/account/wishlist", new { productId = draft });
        var missing = await browser.PostAsync("/api/v1/account/wishlist", new { });

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("NOT_FOUND", (await Read(unknown)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.NotFound, unpublished.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("Choose a product.", (await Read(missing)).GetProperty("errors").GetProperty("productId")[0].GetString());
    }

    [Fact]
    public async Task A_full_wishlist_refuses_more()
    {
        await using var store = await Store.CreateAsync();
        var browser = await store.SignedInAsync();
        var customer = await store.Scalar<Guid>("SELECT id FROM identity.customers LIMIT 1");
        await store.Exec(
            "INSERT INTO identity.wishlist_items (customer_id, product_id) SELECT @c, gen_random_uuid() FROM generate_series(1, 200)", ("c", customer));

        var response = await browser.PostAsync("/api/v1/account/wishlist", new { productId = await store.ActiveProduct() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("full", (await Read(response)).GetProperty("errors").GetProperty("productId")[0].GetString());
    }

    [Fact]
    public async Task State_changes_without_the_csrf_token_are_refused()
    {
        await using var store = await Store.CreateAsync();
        var browser = await store.SignedInAsync();

        var response = await browser.PostAsync("/api/v1/account/wishlist", new { productId = await store.ActiveProduct() }, csrf: false);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---------- stock alerts ----------

    [Fact]
    public async Task A_customer_without_an_email_is_asked_for_one_then_the_alert_is_created()
    {
        await using var store = await Store.CreateAsync();
        var browser = await store.SignedInAsync();
        var variant = await store.SoldOutVariant();

        var first = await browser.PostAsync("/api/v1/account/stock-alerts", new { variantId = variant });
        Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
        Assert.Equal("VALIDATION_FAILED", (await Read(first)).GetProperty("code").GetString());
        Assert.True((await Read(first)).GetProperty("errors").TryGetProperty("email", out _));

        await browser.PatchAsync("/api/v1/me", new { email = "asha@example.com" });
        var second = await browser.PostAsync("/api/v1/account/stock-alerts", new { variantId = variant });

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(variant, (await Read(second)).GetProperty("variantId").GetGuid());
        Assert.Equal(1L, await store.Scalar<long>("SELECT count(*) FROM inventory.stock_alerts WHERE variant_id = @v AND notified_at IS NULL", ("v", variant)));
    }

    [Fact]
    public async Task Sizes_in_stock_unknown_sizes_and_missing_ids_are_refused()
    {
        await using var store = await Store.CreateAsync();
        var browser = await store.SignedInAsync("ravi@example.com");
        var inStock = await store.Scalar<Guid>("SELECT variant_id FROM inventory.stock WHERE on_hand - reserved > 0 LIMIT 1");

        var available = await browser.PostAsync("/api/v1/account/stock-alerts", new { variantId = inStock });
        var unknown = await browser.PostAsync("/api/v1/account/stock-alerts", new { variantId = Guid.NewGuid() });
        var missing = await browser.PostAsync("/api/v1/account/stock-alerts", new { });

        Assert.Equal(HttpStatusCode.BadRequest, available.StatusCode);
        Assert.Equal("This size is in stock now.", (await Read(available)).GetProperty("errors").GetProperty("variantId")[0].GetString());
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
    }

    [Fact]
    public async Task Restocking_emails_each_waiting_customer_once_and_asking_again_re_arms_the_alert()
    {
        await using var store = await Store.CreateAsync();
        var asha = await store.SignedInAsync("asha@example.com");
        var ravi = await store.SignedInAsync("ravi@example.com");
        var variant = await store.SoldOutVariant();
        await asha.PostAsync("/api/v1/account/stock-alerts", new { variantId = variant });
        await asha.PostAsync("/api/v1/account/stock-alerts", new { variantId = variant }); // a second tap keeps one alert
        await ravi.PostAsync("/api/v1/account/stock-alerts", new { variantId = variant });

        await store.RunAlertJob();
        Assert.Empty(await store.Emails()); // still sold out

        await store.Exec("UPDATE inventory.stock SET on_hand = 4 WHERE variant_id = @v", ("v", variant));
        await store.RunAlertJob();
        await store.RunAlertJob();

        var emails = await store.Emails();
        Assert.Equal(new[] { "asha@example.com", "ravi@example.com" }, emails.Select(e => e.To).Order());
        var title = await store.Scalar<string>("SELECT p.title FROM catalog.products p JOIN catalog.variants v ON v.product_id = p.id WHERE v.id = @v", ("v", variant));
        var slug = await store.Scalar<string>("SELECT p.slug FROM catalog.products p JOIN catalog.variants v ON v.product_id = p.id WHERE v.id = @v", ("v", variant));
        Assert.All(emails, e =>
        {
            Assert.Equal($"Back in stock: {title}", e.Subject);
            Assert.Contains($"/products/{slug}?colour=", e.Text);
        });
        Assert.Equal(0L, await store.Scalar<long>("SELECT count(*) FROM inventory.stock_alerts WHERE notified_at IS NULL"));

        // Sold out again, Asha asks again: her alert is pending once more.
        await store.Exec("UPDATE inventory.stock SET on_hand = 0 WHERE variant_id = @v", ("v", variant));
        Assert.Equal(HttpStatusCode.Created, (await asha.PostAsync("/api/v1/account/stock-alerts", new { variantId = variant })).StatusCode);
        Assert.Equal(1L, await store.Scalar<long>("SELECT count(*) FROM inventory.stock_alerts WHERE notified_at IS NULL"));
    }

    [Fact]
    public async Task Stock_that_is_all_reserved_or_a_size_no_longer_sold_sends_nothing()
    {
        await using var store = await Store.CreateAsync();
        var browser = await store.SignedInAsync("asha@example.com");
        var reserved = await store.SoldOutVariant(0);
        var retired = await store.SoldOutVariant(1);
        await browser.PostAsync("/api/v1/account/stock-alerts", new { variantId = reserved });
        await browser.PostAsync("/api/v1/account/stock-alerts", new { variantId = retired });

        await store.Exec("UPDATE inventory.stock SET on_hand = 2, reserved = 2 WHERE variant_id = @v", ("v", reserved));
        await store.Exec("UPDATE inventory.stock SET on_hand = 9 WHERE variant_id = @v", ("v", retired));
        await store.Exec("UPDATE catalog.variants SET is_active = false WHERE id = @v", ("v", retired));
        await store.RunAlertJob();

        Assert.Empty(await store.Emails());
        Assert.Equal(2L, await store.Scalar<long>("SELECT count(*) FROM inventory.stock_alerts WHERE notified_at IS NULL"));
    }

    [Fact]
    public async Task A_customer_waiting_for_too_many_sizes_is_refused()
    {
        await using var store = await Store.CreateAsync();
        var browser = await store.SignedInAsync("asha@example.com");
        var customer = await store.Scalar<Guid>("SELECT id FROM identity.customers LIMIT 1");
        await store.Exec(
            "INSERT INTO inventory.stock_alerts (customer_id, variant_id) SELECT @c, id FROM catalog.variants ORDER BY sku DESC LIMIT 50", ("c", customer));

        var response = await browser.PostAsync("/api/v1/account/stock-alerts", new { variantId = await store.SoldOutVariant() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("50", (await Read(response)).GetProperty("errors").GetProperty("variantId")[0].GetString());
    }

    [Fact]
    public async Task The_alert_job_is_registered_to_run_every_minute()
    {
        await using var store = await Store.CreateAsync();

        var recurring = store.Api.Services.GetServices<RecurringJob>().Single(j => j.JobType == NotifyBackInStockHandler.Type);

        Assert.Equal(TimeSpan.FromMinutes(1), recurring.Every);
    }

    [Theory]
    [InlineData("Sky Blue", "sky-blue")]
    [InlineData(" Off-White ", "off-white")]
    [InlineData("Navy", "navy")]
    public void The_email_link_uses_the_colour_as_written_in_product_urls(string name, string key) =>
        Assert.Equal(key, NotifyBackInStockHandler.ColourKey(name));
}
