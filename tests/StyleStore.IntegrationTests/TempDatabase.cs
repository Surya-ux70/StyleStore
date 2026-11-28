using Npgsql;

namespace StyleStore.IntegrationTests;

/// <summary>
/// A throwaway, empty database on the server named by TEST_CONNECTION_STRING (a Npgsql key=value
/// string whose role may CREATE DATABASE). Dropped on dispose. The database named in the string is
/// only the entry point; tests never write to it.
/// </summary>
public sealed class TempDatabase : IAsyncDisposable
{
    public const string EnvVar = "TEST_CONNECTION_STRING";

    private readonly string _adminConnectionString;
    private readonly string _name;

    private TempDatabase(string adminConnectionString, string name, string connectionString)
    {
        _adminConnectionString = adminConnectionString;
        _name = name;
        ConnectionString = connectionString;
    }

    /// <summary>Connection string for the throwaway database.</summary>
    public string ConnectionString { get; }

    public static async Task<TempDatabase> CreateAsync()
    {
        var raw = Environment.GetEnvironmentVariable(EnvVar);
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException(
                $"{EnvVar} is not set. Point it at a PostgreSQL server whose role may CREATE DATABASE, e.g. " +
                "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=...");
        }

        // Admin connection: no pooling, so DROP DATABASE is never blocked by our own idle connections.
        var admin = new NpgsqlConnectionStringBuilder(raw) { Pooling = false }.ConnectionString;
        var name = $"stylestore_test_{Guid.NewGuid():N}";

        await using (var conn = new NpgsqlConnection(admin))
        {
            await conn.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", conn);
            await create.ExecuteNonQueryAsync();
        }

        return new TempDatabase(admin, name, new NpgsqlConnectionStringBuilder(raw) { Database = name }.ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(_adminConnectionString);
        await conn.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)", conn);
        await drop.ExecuteNonQueryAsync();
    }
}
