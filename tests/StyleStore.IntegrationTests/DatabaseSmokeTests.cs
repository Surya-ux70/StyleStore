using Npgsql;

namespace StyleStore.IntegrationTests;

[Collection(PostgresCollection.Name)]
public class DatabaseSmokeTests(PostgresFixture db)
{
    [Fact]
    public async Task Runs_on_postgres_17_or_newer()
    {
        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SHOW server_version_num", conn);
        var version = int.Parse((string)(await cmd.ExecuteScalarAsync())!);
        Assert.True(version >= 170000, $"Expected PostgreSQL 17+, got server_version_num={version}");
    }

    [Fact]
    public async Task Required_extensions_are_installed()
    {
        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT extname FROM pg_extension WHERE extname IN ('pg_trgm','pgcrypto') ORDER BY extname", conn);
        var found = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            found.Add(reader.GetString(0));
        }

        Assert.Equal(["pg_trgm", "pgcrypto"], found);
    }

    [Fact]
    public void Test_database_is_a_throwaway_not_the_entry_point()
    {
        var name = new NpgsqlConnectionStringBuilder(db.ConnectionString).Database;
        Assert.StartsWith("stylestore_test_", name);
    }
}
