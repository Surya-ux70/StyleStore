using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Api.Seeding;
using StyleStore.Platform;
using StyleStore.Platform.Outbox;

namespace StyleStore.IntegrationTests;

/// <summary>Response caching, ETags, cache eviction by the worker's notification, the rate limit and the shape of every error.</summary>
public class CachingAndProblemsTests
{
    private const string CacheControl = "public, max-age=60, stale-while-revalidate=300";

    // ---------- headers and ETag ----------

    [Theory]
    [InlineData("/api/v1/catalog/products?limit=2")]
    [InlineData("/api/v1/catalog/facets?category=shirts")]
    [InlineData("/api/v1/search/suggest?q=jea")]
    [InlineData("/api/v1/content/navigation")]
    [InlineData("/api/v1/catalog/listings/shirts")]
    [InlineData("/api/v1/shipping/serviceability?pincode=560001")]
    [InlineData("PRODUCT")]
    public async Task Cached_routes_carry_cache_control_and_an_etag(string path)
    {
        await using var api = await CachedApi.CreateAsync();
        if (path == "PRODUCT")
        {
            path = "/api/v1/catalog/products/" + await api.Scalar<string>("SELECT slug FROM catalog.products ORDER BY slug LIMIT 1");
        }

        var response = await api.Client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(CacheControl, response.Headers.CacheControl?.ToString());
        var etag = response.Headers.ETag?.Tag;
        Assert.NotNull(etag);
        Assert.StartsWith("\"", etag);
    }

    [Fact]
    public async Task A_matching_if_none_match_gets_an_empty_304_and_a_different_one_gets_the_page()
    {
        await using var api = await CachedApi.CreateAsync();
        const string path = "/api/v1/catalog/products?limit=3";
        var first = await api.Client.GetAsync(path);
        var etag = first.Headers.ETag!.Tag;

        var again = await Send(api.Client, path, etag);
        var other = await Send(api.Client, path, "\"something-else\"");
        var star = await Send(api.Client, path, "*");

        Assert.Equal(HttpStatusCode.NotModified, again.StatusCode);
        Assert.Empty(await again.Content.ReadAsStringAsync());
        Assert.Equal(etag, again.Headers.ETag?.Tag);
        Assert.Equal(CacheControl, again.Headers.CacheControl?.ToString());
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Equal(HttpStatusCode.NotModified, star.StatusCode);
    }

    [Fact]
    public async Task The_etag_depends_on_the_content_and_not_on_the_request()
    {
        await using var api = await CachedApi.CreateAsync();

        var a = (await api.Client.GetAsync("/api/v1/catalog/products?limit=1")).Headers.ETag!.Tag;
        var b = (await api.Client.GetAsync("/api/v1/catalog/products?limit=1")).Headers.ETag!.Tag;
        var c = (await api.Client.GetAsync("/api/v1/catalog/products?limit=2")).Headers.ETag!.Tag;

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    // ---------- the cache itself ----------

    [Fact]
    public async Task A_second_request_is_answered_from_the_cache_even_if_the_database_changed_underneath()
    {
        await using var api = await CachedApi.CreateAsync();
        const string path = "/api/v1/catalog/products?limit=1&sort=price_asc";
        var (id, title) = await FirstItem(api, path);

        await api.Exec("UPDATE catalog.products SET title = 'Changed Behind The Cache' WHERE id = @id", ("id", Guid.Parse(id)));
        var (_, cachedTitle) = await FirstItem(api, path);

        Assert.Equal(title, cachedTitle);
    }

    [Fact]
    public async Task A_product_change_event_evicts_the_cache_through_the_worker_notification()
    {
        await using var api = await CachedApi.CreateAsync();
        const string path = "/api/v1/catalog/products?limit=1&sort=price_asc";
        var (id, oldTitle) = await FirstItem(api, path);
        var oldEtag = (await api.Client.GetAsync(path)).Headers.ETag!.Tag;

        await api.Exec("UPDATE catalog.products SET title = 'Fresh After Eviction' WHERE id = @id", ("id", Guid.Parse(id)));
        Assert.Equal(oldTitle, (await FirstItem(api, path)).Title); // still cached: nothing told the API yet

        await api.Exec(
            "INSERT INTO platform.outbox_messages (id, type, payload, occurred_at) VALUES (gen_random_uuid(), 'ProductChanged', jsonb_build_object('productId', @p::text), now())",
            ("p", Guid.Parse(id)));
        await api.ProcessAsync(); // the outbox queues RebuildFacets; the job rebuilds facets, then sends NOTIFY

        var title = await Eventually(async () => (await FirstItem(api, path)).Title, t => t == "Fresh After Eviction");
        Assert.Equal("Fresh After Eviction", title);
        Assert.NotEqual(oldEtag, (await api.Client.GetAsync(path)).Headers.ETag!.Tag);
    }

    [Fact]
    public async Task Every_cached_route_is_evicted_by_the_same_notification()
    {
        await using var api = await CachedApi.CreateAsync();
        var slug = await api.Scalar<string>("SELECT slug FROM catalog.products ORDER BY slug LIMIT 1");
        string[] paths = ["/api/v1/catalog/facets?category=shirts", $"/api/v1/catalog/products/{slug}", "/api/v1/content/navigation"];
        var before = new List<string>();
        foreach (var path in paths)
        {
            before.Add(await (await api.Client.GetAsync(path)).Content.ReadAsStringAsync());
        }

        await api.Exec("UPDATE catalog.products SET title = 'Everything Changed' WHERE slug = @s", ("s", slug));
        await api.Exec("UPDATE catalog.categories SET name = 'Renamed Shirts' WHERE slug = 'shirts'");
        await api.Exec("UPDATE catalog.variant_facets SET in_stock = false WHERE key = 'size' AND value = 'M'"); // changes the facet counts
        await api.Exec("SELECT pg_notify('catalog_changed', 'test')");

        for (var i = 0; i < paths.Length; i++)
        {
            var path = paths[i];
            var previous = before[i];
            var body = await Eventually(async () => await (await api.Client.GetAsync(path)).Content.ReadAsStringAsync(), b => b != previous);
            Assert.NotEqual(previous, body);
        }
    }

    // ---------- live stock and errors are never cached ----------

    [Fact]
    public async Task Availability_is_never_cached_and_shows_stock_changes_at_once()
    {
        await using var api = await CachedApi.CreateAsync();
        var (productId, variantId) = (await api.Query(
            "SELECT product_id::text, id::text FROM catalog.variants ORDER BY id LIMIT 1", r => (r.GetString(0), r.GetString(1)))).Single();
        var path = $"/api/v1/catalog/products/{productId}/availability";

        async Task<string> StockNow()
        {
            var response = await api.Client.GetAsync(path);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            Assert.Null(response.Headers.ETag);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return doc.RootElement.GetProperty("variants").EnumerateArray()
                .Single(v => v.GetProperty("variantId").GetString() == variantId).GetProperty("stock").GetString()!;
        }

        await api.Exec($"UPDATE inventory.stock SET on_hand = 50, reserved = 0, low_stock_threshold = 3 WHERE variant_id = '{variantId}'");
        Assert.Equal("in_stock", await StockNow());
        await api.Exec($"UPDATE inventory.stock SET on_hand = 0 WHERE variant_id = '{variantId}'");
        Assert.Equal("out", await StockNow());
    }

    [Theory]
    [InlineData("/api/v1/catalog/products/no-such-product")]
    [InlineData("/api/v1/catalog/products?sort=cheapest")]
    [InlineData("/api/v1/catalog/products/00000000-0000-0000-0000-000000000001/availability")]
    public async Task Errors_are_never_cached_and_have_no_etag(string path)
    {
        await using var api = await CachedApi.CreateAsync();

        var response = await api.Client.GetAsync(path);

        Assert.False(response.IsSuccessStatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Null(response.Headers.ETag);
    }

    // ---------- rate limit ----------

    [Fact]
    public async Task The_public_catalog_limit_is_per_ip_counts_cached_answers_and_returns_a_429_problem()
    {
        await using var api = await CachedApi.CreateAsync(permitPerMinute: 5);

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await api.Client.GetAsync("/api/v1/catalog/products?limit=1")).StatusCode); // 1 miss, 4 cache hits
        }

        var limited = await api.Client.GetAsync("/api/v1/search/suggest?q=jea"); // other groups share the same budget
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("application/problem+json", limited.Content.Headers.ContentType?.MediaType);
        Assert.InRange(int.Parse(limited.Headers.GetValues("Retry-After").Single()), 1, 60);
        using var doc = JsonDocument.Parse(await limited.Content.ReadAsStringAsync());
        Assert.Equal("RATE_LIMITED", doc.RootElement.GetProperty("code").GetString());
        Assert.Equal(429, doc.RootElement.GetProperty("status").GetInt32());

        // Health checks are not part of the public catalog limit.
        Assert.Equal(HttpStatusCode.OK, (await api.Client.GetAsync("/api/health")).StatusCode);
    }

    // ---------- problem details everywhere ----------

    [Fact]
    public async Task An_unknown_route_is_a_404_problem_with_a_code()
    {
        await using var api = await CachedApi.CreateAsync();

        var response = await api.Client.GetAsync("/api/v1/nothing-here");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("NOT_FOUND", doc.RootElement.GetProperty("code").GetString());
        Assert.Equal("https://stylestore.local/errors/not-found", doc.RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public async Task Validation_and_not_found_problems_share_one_shape()
    {
        await using var api = await CachedApi.CreateAsync();

        foreach (var (path, code, status) in new[]
        {
            ("/api/v1/catalog/products?limit=0", "VALIDATION_FAILED", 400),
            ("/api/v1/catalog/products/nope", "NOT_FOUND", 404),
        })
        {
            var response = await api.Client.GetAsync(path);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(code, doc.RootElement.GetProperty("code").GetString());
            Assert.Equal(status, doc.RootElement.GetProperty("status").GetInt32());
            Assert.Equal("https://stylestore.local/errors/" + code.ToLowerInvariant().Replace('_', '-'), doc.RootElement.GetProperty("type").GetString());
            Assert.True(doc.RootElement.TryGetProperty("traceId", out _));
        }
    }

    [Fact]
    public async Task A_server_error_is_a_500_problem_that_leaks_nothing()
    {
        var unreachable = "Host=127.0.0.1;Port=1;Database=x;Username=u;Password=secret-pw;Timeout=2";
        await using var factory = new ApiFactory(unreachable);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/catalog/products");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        Assert.Equal("INTERNAL_ERROR", doc.RootElement.GetProperty("code").GetString());
        Assert.True(doc.RootElement.TryGetProperty("traceId", out _));
        Assert.DoesNotContain("secret-pw", text);
        Assert.DoesNotContain("Npgsql", text);
        Assert.DoesNotContain("127.0.0.1", text);
        Assert.DoesNotContain(" at ", text); // no stack trace
    }

    // ---------- helpers ----------

    private static async Task<HttpResponseMessage> Send(HttpClient client, string path, string ifNoneMatch)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        return await client.SendAsync(request);
    }

    private static async Task<(string Id, string Title)> FirstItem(CachedApi api, string path)
    {
        using var doc = JsonDocument.Parse(await api.Client.GetStringAsync(path));
        var item = doc.RootElement.GetProperty("items")[0];
        return (item.GetProperty("id").GetString()!, item.GetProperty("title").GetString()!);
    }

    private static async Task<T> Eventually<T>(Func<Task<T>> read, Func<T, bool> done)
    {
        T value = await read();
        for (var i = 0; i < 50 && !done(value); i++)
        {
            await Task.Delay(100);
            value = await read();
        }

        return value;
    }

    /// <summary>A private seeded database behind an API with caching on, its facets built, and a dispatcher like the worker's.</summary>
    private sealed class CachedApi : IAsyncDisposable
    {
        private readonly TempDatabase _database;
        private readonly ApiFactory _factory;
        private readonly WebApplicationFactoryHandle _host;

        private CachedApi(TempDatabase database, ApiFactory factory, WebApplicationFactoryHandle host)
        {
            _database = database;
            _factory = factory;
            _host = host;
            Client = host.Client;
        }

        public HttpClient Client { get; }

        public OutboxDispatcher Dispatcher => _host.Services.GetRequiredService<OutboxDispatcher>();

        /// <summary>What the worker does: deliver outbox events (which queue jobs), then run the jobs.</summary>
        public async Task ProcessAsync()
        {
            await Dispatcher.DrainAsync(default);
            await _host.Services.GetRequiredService<StyleStore.Platform.Jobs.JobRunner>().DrainAsync();
        }

        public static async Task<CachedApi> CreateAsync(int? permitPerMinute = null)
        {
            var database = await TempDatabase.CreateAsync();
            var code = await SeedCommand.TryRunAsync(
                ["seed", "--connection", database.ConnectionString], new StringWriter(), new StringWriter(), environmentName: "Development");
            Assert.Equal(0, code);

            var factory = new ApiFactory(database.ConnectionString, cacheSeconds: 60, permitPerMinute: permitPerMinute);
            var host = new WebApplicationFactoryHandle(factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddOutboxDispatcher().AddJobRunner())));
            var api = new CachedApi(database, factory, host);
            await api.ProcessAsync();
            await api.WaitForListenerAsync();
            return api;
        }

        public Task<int> Exec(string sql, params (string Name, object? Value)[] p) => TestDb.ExecAsync(_database.ConnectionString, sql, p);

        public Task<T> Scalar<T>(string sql) => TestDb.ScalarAsync<T>(_database.ConnectionString, sql);

        public Task<List<T>> Query<T>(string sql, Func<Npgsql.NpgsqlDataReader, T> map) => TestDb.QueryAsync(_database.ConnectionString, sql, map);

        /// <summary>Waits until the API's change listener is connected, so a test cannot race its first eviction.</summary>
        private async Task WaitForListenerAsync()
        {
            for (var i = 0; i < 100; i++)
            {
                var listening = await Scalar<long>(
                    "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND query ILIKE 'LISTEN catalog_changed%'");
                if (listening > 0)
                {
                    await Task.Delay(200); // its first eviction, done on connect
                    return;
                }

                await Task.Delay(100);
            }

            throw new TimeoutException("The catalog change listener never connected.");
        }

        public async ValueTask DisposeAsync()
        {
            await _host.DisposeAsync();
            await _factory.DisposeAsync();
            await _database.DisposeAsync();
        }
    }

    /// <summary>The derived factory that has the dispatcher registered, plus its client.</summary>
    private sealed class WebApplicationFactoryHandle : IAsyncDisposable
    {
        private readonly Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> _factory;

        public WebApplicationFactoryHandle(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory)
        {
            _factory = factory;
            Client = factory.CreateClient();
        }

        public HttpClient Client { get; }

        public IServiceProvider Services => _factory.Services;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _factory.DisposeAsync();
        }
    }
}
