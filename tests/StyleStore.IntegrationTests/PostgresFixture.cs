using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Migrations;

namespace StyleStore.IntegrationTests;

/// <summary>
/// Creates one throwaway PostgreSQL database per test run, applies all migrations, and drops it afterwards.
/// The server comes from the TEST_CONNECTION_STRING environment variable (a Npgsql
/// key=value string). Its role must be allowed to run CREATE DATABASE. The database
/// named in the string is only used as the entry point; tests never write to it.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string EnvVar = "TEST_CONNECTION_STRING";

    private string _adminConnectionString = "";
    private string _databaseName = "";

    /// <summary>Connection string for the throwaway database.</summary>
    public string ConnectionString { get; private set; } = "";

    public async Task InitializeAsync()
    {
        var raw = Environment.GetEnvironmentVariable(EnvVar);
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException(
                $"{EnvVar} is not set. Point it at a PostgreSQL server whose role may CREATE DATABASE, e.g. " +
                "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=...");
        }

        // Admin connection: no pooling, so DROP DATABASE is never blocked by our own idle connections.
        _adminConnectionString = new NpgsqlConnectionStringBuilder(raw) { Pooling = false }.ConnectionString;
        _databaseName = $"stylestore_test_{Guid.NewGuid():N}";

        await using (var admin = new NpgsqlConnection(_adminConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        ConnectionString = new NpgsqlConnectionStringBuilder(raw) { Database = _databaseName }.ConnectionString;

        // Apply the real migrations; they also enable pg_trgm and pgcrypto.
        await using var context = CommerceDbContextFactory.Create(ConnectionString);
        await context.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_databaseName.Length == 0)
        {
            return;
        }

        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
