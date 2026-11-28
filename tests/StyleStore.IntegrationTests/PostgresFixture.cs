using Microsoft.EntityFrameworkCore;
using StyleStore.Migrations;

namespace StyleStore.IntegrationTests;

/// <summary>
/// Creates one throwaway PostgreSQL database per test run, applies all migrations, and drops it afterwards.
/// See <see cref="TempDatabase"/> for how the server is chosen (TEST_CONNECTION_STRING).
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string EnvVar = TempDatabase.EnvVar;

    private TempDatabase? _database;

    /// <summary>Connection string for the migrated throwaway database.</summary>
    public string ConnectionString { get; private set; } = "";

    public async Task InitializeAsync()
    {
        _database = await TempDatabase.CreateAsync();
        ConnectionString = _database.ConnectionString;

        // Apply the real migrations; they also enable pg_trgm and pgcrypto.
        await using var context = CommerceDbContextFactory.Create(ConnectionString);
        await context.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
