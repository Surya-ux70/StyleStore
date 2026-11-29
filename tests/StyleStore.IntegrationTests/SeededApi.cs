using StyleStore.Api.Seeding;

namespace StyleStore.IntegrationTests;

/// <summary>A private database with the development seed behind its own API, for tests that change data.</summary>
internal sealed class SeededApi : IAsyncDisposable
{
    private readonly TempDatabase _database;

    private SeededApi(TempDatabase database, ApiFactory factory)
    {
        _database = database;
        Factory = factory;
        Client = factory.CreateClient();
    }

    public ApiFactory Factory { get; }

    public HttpClient Client { get; }

    public string ConnectionString => _database.ConnectionString;

    public static async Task<SeededApi> CreateAsync()
    {
        var database = await TempDatabase.CreateAsync();
        var code = await SeedCommand.TryRunAsync(
            ["seed", "--connection", database.ConnectionString], new StringWriter(), new StringWriter(), environmentName: "Development");
        Assert.Equal(0, code);
        return new SeededApi(database, new ApiFactory(database.ConnectionString));
    }

    public Task<int> Exec(string sql, params (string Name, object? Value)[] parameters) => TestDb.ExecAsync(_database.ConnectionString, sql, parameters);

    public Task<T> Scalar<T>(string sql, params (string Name, object? Value)[] parameters) => TestDb.ScalarAsync<T>(_database.ConnectionString, sql, parameters);

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();
        await _database.DisposeAsync();
    }
}
