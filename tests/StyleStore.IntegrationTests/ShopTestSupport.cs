using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Api.Seeding;

namespace StyleStore.IntegrationTests;

/// <summary>
/// A seeded throwaway database with the real API on top (fake clock and SMS), for the bag and checkout tests. Each test
/// gets its own store, so tests can change stock and prices freely.
/// </summary>
public sealed class Shop : IAsyncDisposable
{
    private readonly TempDatabase _database;

    private Shop(TempDatabase database, Action<IServiceCollection>? services, Dictionary<string, string?>? settings)
    {
        _database = database;
        Api = new AuthApi(database.ConnectionString, services, settings);
    }

    public AuthApi Api { get; }

    public string ConnectionString => _database.ConnectionString;

    public static async Task<Shop> CreateAsync(Action<IServiceCollection>? services = null, Dictionary<string, string?>? settings = null)
    {
        var database = await TempDatabase.CreateAsync();
        var code = await SeedCommand.TryRunAsync(
            ["seed", "--connection", database.ConnectionString], new StringWriter(), new StringWriter(), environmentName: "Development");
        Assert.Equal(0, code);
        return new Shop(database, services, settings);
    }

    public static string NewPhone() => "9" + Random.Shared.NextInt64(100_000_000, 999_999_999);

    public async Task<Browser> SignedInAsync(Browser? browser = null)
    {
        browser ??= Api.NewBrowser();
        await browser.SignInAsync(NewPhone());
        return browser;
    }

    public Task<T> Scalar<T>(string sql, params (string Name, object? Value)[] parameters) => TestDb.ScalarAsync<T>(ConnectionString, sql, parameters);

    public Task<int> Exec(string sql, params (string Name, object? Value)[] parameters) => TestDb.ExecAsync(ConnectionString, sql, parameters);

    /// <summary>A sellable variant (active, of an active product), the n-th by SKU, with exactly <paramref name="stock"/> units available.</summary>
    public async Task<Guid> Variant(int offset = 0, int stock = 5)
    {
        var id = await Scalar<Guid>(
            """
            SELECT v.id FROM catalog.variants v JOIN catalog.products p ON p.id = v.product_id AND p.status = 'active'
             WHERE v.is_active ORDER BY v.sku OFFSET @o LIMIT 1
            """, ("o", offset));
        await SetStock(id, stock);
        return id;
    }

    /// <summary>Another sellable variant of the same colour as <paramref name="variantId"/> (a different size).</summary>
    public async Task<Guid> OtherSize(Guid variantId, int stock = 5)
    {
        var id = await Scalar<Guid>(
            """
            SELECT o.id FROM catalog.variants v JOIN catalog.variants o ON o.colour_id = v.colour_id AND o.id <> v.id AND o.is_active
             WHERE v.id = @id ORDER BY o.size_sort LIMIT 1
            """, ("id", variantId));
        await SetStock(id, stock);
        return id;
    }

    public Task SetStock(Guid variantId, int onHand) =>
        Exec(
            """
            INSERT INTO inventory.stock (variant_id, on_hand, reserved) VALUES (@id, @n, 0)
            ON CONFLICT (variant_id) DO UPDATE SET on_hand = @n, reserved = 0
            """, ("id", variantId), ("n", onHand));

    public static async Task<JsonElement> Read(HttpResponseMessage response) => await Browser.ReadAsync(response);

    public async ValueTask DisposeAsync()
    {
        await Api.DisposeAsync();
        await _database.DisposeAsync();
    }
}
