using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StyleStore.Api.Seeding;
using StyleStore.Catalog;
using StyleStore.Inventory;
using StyleStore.Persistence;
using StyleStore.Platform;
using StyleStore.Platform.Outbox;
using StyleStore.SharedKernel;

namespace StyleStore.IntegrationTests;

/// <summary>
/// The outbox dispatcher and the FacetProjector against a freshly seeded database (each test gets its own,
/// because they change data). The services are wired exactly like the worker wires them.
/// </summary>
public class FacetProjectorTests
{
    [Fact]
    public async Task Dispatching_the_seed_events_builds_facets_for_every_product_and_finishes_the_outbox()
    {
        await using var h = await Harness.CreateAsync();

        var handled = await h.ProcessAsync();

        Assert.Equal(60, handled);
        Assert.Equal(0, await h.Count("SELECT count(*) FROM platform.outbox_messages WHERE processed_at IS NULL"));
        Assert.Equal(0, await h.Count("SELECT count(*) FROM platform.outbox_messages WHERE error IS NOT NULL"));
        Assert.Equal(60, await h.Count("SELECT count(DISTINCT product_id) FROM catalog.variant_facets"));
        // Every variant has exactly one size and one colour facet, plus fit and material from the product.
        Assert.Equal(0, await h.Count(
            """
            SELECT count(*) FROM catalog.variants v
             WHERE (SELECT count(*) FROM catalog.variant_facets f WHERE f.variant_id = v.id AND f.key = 'size') <> 1
                OR (SELECT count(*) FROM catalog.variant_facets f WHERE f.variant_id = v.id AND f.key = 'colour') <> 1
                OR (SELECT count(*) FROM catalog.variant_facets f WHERE f.variant_id = v.id AND f.key = 'fit') <> 1
                OR (SELECT count(*) FROM catalog.variant_facets f WHERE f.variant_id = v.id AND f.key = 'material') <> 1
            """));
    }

    [Fact]
    public async Task In_stock_follows_on_hand_minus_reserved_and_matches_the_stock_table_for_every_variant()
    {
        await using var h = await Harness.CreateAsync();
        await h.ProcessAsync();

        Assert.Equal(0, await h.Count(
            """
            SELECT count(*) FROM catalog.variant_facets f
              JOIN inventory.stock s ON s.variant_id = f.variant_id
             WHERE f.in_stock <> (s.on_hand - s.reserved > 0)
            """));
        // The seed makes about 12% of variants out of stock, so both values must occur.
        Assert.True(await h.Count("SELECT count(*) FROM catalog.variant_facets WHERE in_stock") > 0);
        Assert.True(await h.Count("SELECT count(*) FROM catalog.variant_facets WHERE NOT in_stock") > 0);
    }

    [Fact]
    public async Task A_black_shirt_in_size_M_is_findable_through_the_facets()
    {
        await using var h = await Harness.CreateAsync();
        await h.ProcessAsync();

        // The LLD's matching rule: one in-stock variant satisfies size and colour together.
        var matches = await h.Count(
            """
            SELECT count(*) FROM (
              SELECT f.product_id
                FROM catalog.variant_facets f
                JOIN catalog.product_categories pc ON pc.product_id = f.product_id
                JOIN catalog.categories c ON c.id = pc.category_id AND c.slug = 'shirts'
               WHERE f.in_stock AND (f.key, f.value) IN (('size', 'M'), ('colour', 'black'))
               GROUP BY f.variant_id, f.product_id
              HAVING count(DISTINCT f.key) = 2) x
            """);

        Assert.True(matches >= 5, $"Expected at least 5 black shirts in size M, found {matches}.");
    }

    [Fact]
    public async Task A_stock_change_followed_by_a_new_event_flips_in_stock_and_rebuilding_twice_changes_nothing()
    {
        await using var h = await Harness.CreateAsync();
        await h.ProcessAsync();
        var variantId = await h.ScalarAsync<Guid>(
            "SELECT variant_id FROM catalog.variant_facets WHERE in_stock AND key = 'size' LIMIT 1");
        var productId = await h.ScalarAsync<Guid>("SELECT product_id FROM catalog.variants WHERE id = @v", ("v", variantId));

        await h.Exec("UPDATE inventory.stock SET on_hand = 0, reserved = 0 WHERE variant_id = @v", ("v", variantId));
        await h.QueueProductChanged(productId);
        await h.ProcessAsync();
        var afterFirst = await h.Fingerprint(productId);

        Assert.False(await h.ScalarAsync<bool>(
            "SELECT bool_and(in_stock) FROM catalog.variant_facets WHERE variant_id = @v", ("v", variantId)));

        await h.QueueProductChanged(productId);
        await h.ProcessAsync();
        Assert.Equal(afterFirst, await h.Fingerprint(productId));
    }

    [Fact]
    public async Task Inactive_variants_get_no_facets_and_an_event_for_a_missing_product_is_not_an_error()
    {
        await using var h = await Harness.CreateAsync();
        await h.ProcessAsync();
        var variantId = await h.ScalarAsync<Guid>("SELECT id FROM catalog.variants LIMIT 1");
        var productId = await h.ScalarAsync<Guid>("SELECT product_id FROM catalog.variants WHERE id = @v", ("v", variantId));

        await h.Exec("UPDATE catalog.variants SET is_active = false WHERE id = @v", ("v", variantId));
        await h.QueueProductChanged(productId);
        await h.ProcessAsync();
        Assert.Equal(0, await h.Count("SELECT count(*) FROM catalog.variant_facets WHERE variant_id = '" + variantId + "'"));

        var ghost = Guid.NewGuid();
        await h.QueueProductChanged(ghost);
        await h.ProcessAsync();
        Assert.Equal(0, await h.Count("SELECT count(*) FROM platform.outbox_messages WHERE processed_at IS NULL"));
        Assert.Equal(0, await h.Count("SELECT count(*) FROM catalog.variant_facets WHERE product_id = '" + ghost + "'"));
    }

    [Fact]
    public async Task A_broken_event_is_retried_then_parked_and_does_not_block_the_others()
    {
        await using var h = await Harness.CreateAsync();
        var bad = Guid.NewGuid();
        await h.Exec(
            "INSERT INTO platform.outbox_messages (id, type, payload, occurred_at) VALUES (@id, 'ProductChanged', '{}'::jsonb, now())",
            ("id", bad));

        await h.ProcessAsync();

        Assert.Equal(60, await h.Count("SELECT count(*) FROM platform.outbox_messages WHERE processed_at IS NOT NULL"));
        Assert.Equal(60, await h.Count("SELECT count(DISTINCT product_id) FROM catalog.variant_facets"));
        var row = await TestDb.QueryAsync(h.ConnectionString,
            "SELECT attempts, processed_at IS NULL, error FROM platform.outbox_messages WHERE id = @id",
            r => (Attempts: r.GetInt32(0), Pending: r.GetBoolean(1), Error: r.GetString(2)), ("id", bad));
        Assert.Equal(OutboxDispatcher.MaxAttempts, row.Single().Attempts);
        Assert.True(row.Single().Pending, "A parked event stays unprocessed so someone can see it.");
        Assert.Contains("productId", row.Single().Error);

        // Parked means it is no longer picked up.
        Assert.Equal(0, await h.Dispatcher.DispatchBatchAsync(default));
    }

    [Fact]
    public async Task An_event_type_nobody_handles_is_marked_processed_with_a_note()
    {
        await using var h = await Harness.CreateAsync();
        await h.Exec("DELETE FROM platform.outbox_messages");
        await h.Exec(
            "INSERT INTO platform.outbox_messages (id, type, payload, occurred_at) VALUES (gen_random_uuid(), 'SomethingNew', '{}'::jsonb, now())");

        Assert.Equal(1, await h.ProcessAsync());

        var error = await h.ScalarAsync<string>("SELECT error FROM platform.outbox_messages");
        Assert.Contains("SomethingNew", error);
        Assert.Equal(0, await h.Count("SELECT count(*) FROM platform.outbox_messages WHERE processed_at IS NULL"));
    }

    [Fact]
    public async Task Two_dispatchers_running_together_handle_each_event_exactly_once()
    {
        await using var h = await Harness.CreateAsync();

        await Task.WhenAll(h.Dispatcher.DrainAsync(default), h.Dispatcher.DrainAsync(default));
        await h.Runner.DrainAsync();

        Assert.Equal(0, await h.Count("SELECT count(*) FROM platform.outbox_messages WHERE processed_at IS NULL"));
        Assert.Equal(0, await h.Count("SELECT count(*) FROM platform.outbox_messages WHERE attempts <> 1"));
        Assert.Equal(0, await h.Count("SELECT count(*) FROM platform.outbox_messages WHERE error IS NOT NULL"));
        Assert.Equal(60, await h.Count("SELECT count(DISTINCT product_id) FROM catalog.variant_facets"));
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly TempDatabase _database;
        private readonly ServiceProvider _services;

        private Harness(TempDatabase database, ServiceProvider services)
        {
            _database = database;
            _services = services;
        }

        public string ConnectionString => _database.ConnectionString;

        public OutboxDispatcher Dispatcher => _services.GetRequiredService<OutboxDispatcher>();

        public StyleStore.Platform.Jobs.JobRunner Runner => _services.GetRequiredService<StyleStore.Platform.Jobs.JobRunner>();

        /// <summary>What the worker does: deliver outbox events (which queue jobs), then run the jobs. Returns the events handled.</summary>
        public async Task<int> ProcessAsync()
        {
            var handled = await Dispatcher.DrainAsync(default);
            await Runner.DrainAsync();
            return handled;
        }

        public static async Task<Harness> CreateAsync()
        {
            var database = await TempDatabase.CreateAsync();
            var code = await SeedCommand.TryRunAsync(
                ["seed", "--connection", database.ConnectionString], new StringWriter(), new StringWriter(), environmentName: "Development");
            Assert.Equal(0, code);

            // Same wiring as src/StyleStore.Worker/Program.cs.
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = database.ConnectionString, ["Jobs:FacetDebounceSeconds"] = "0" })
                .Build());
            services.AddLogging(b => b.SetMinimumLevel(LogLevel.None));
            services.AddSingleton<IClock, SystemClock>();
            services.AddPersistence();
            services.AddCatalog();
            services.AddInventory();
            services.AddPlatform();
            services.AddOutboxDispatcher();
            services.AddJobRunner();
            return new Harness(database, services.BuildServiceProvider());
        }

        public Task<long> Count(string sql) => ScalarAsync<long>(sql);

        public Task<T> ScalarAsync<T>(string sql, params (string Name, object? Value)[] p) => TestDb.ScalarAsync<T>(ConnectionString, sql, p);

        public Task<int> Exec(string sql, params (string Name, object? Value)[] p) => TestDb.ExecAsync(ConnectionString, sql, p);

        public Task QueueProductChanged(Guid productId) => Exec(
            "INSERT INTO platform.outbox_messages (id, type, payload, occurred_at) VALUES (gen_random_uuid(), 'ProductChanged', jsonb_build_object('productId', @p::text), now())",
            ("p", productId));

        public Task<string> Fingerprint(Guid productId) => ScalarAsync<string>(
            "SELECT string_agg(variant_id || key || value || in_stock, ',' ORDER BY variant_id, key, value) FROM catalog.variant_facets WHERE product_id = @p",
            ("p", productId));

        public async ValueTask DisposeAsync()
        {
            await _services.DisposeAsync();
            await _database.DisposeAsync();
        }
    }
}
