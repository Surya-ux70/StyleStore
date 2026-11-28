using StyleStore.Api.Seeding;

namespace StyleStore.IntegrationTests;

/// <summary>How the seed command behaves around the data: re-runs, reset, guards and reproducibility. One database per test.</summary>
public class SeedCommandTests
{
    [Theory]
    [InlineData]
    [InlineData("--urls", "http://localhost:5080")]
    [InlineData("migrate")]
    public async Task Anything_that_is_not_the_seed_command_is_left_for_the_web_host(params string[] args)
    {
        Assert.Null(await SeedCommand.TryRunAsync(args));
    }

    [Fact]
    public async Task Running_twice_does_not_duplicate_anything()
    {
        await using var database = await TempDatabase.CreateAsync();
        Assert.Equal(0, (await RunAsync(database, "seed")).Code);

        var second = await RunAsync(database, "seed");

        Assert.Equal(0, second.Code);
        Assert.Contains("already has 60 products", second.Out);
        Assert.Equal(60, await Count(database, "SELECT count(*) FROM catalog.products"));
        Assert.Equal(60, await Count(database, "SELECT count(*) FROM platform.outbox_messages"));
    }

    [Fact]
    public async Task Reset_replaces_the_catalog_restarts_ids_and_leaves_unrelated_tables_alone()
    {
        await using var database = await TempDatabase.CreateAsync();
        await RunAsync(database, "seed");
        var before = await TestDb.QueryAsync(database.ConnectionString, "SELECT id FROM catalog.products", r => r.GetGuid(0));
        await TestDb.ExecAsync(database.ConnectionString,
            "INSERT INTO platform.jobs (id, type, payload) VALUES (@id, 'KeepMe', '{}'::jsonb)", ("id", Guid.NewGuid()));

        var reset = await RunAsync(database, "seed", "--reset");

        Assert.Equal(0, reset.Code);
        var after = await TestDb.QueryAsync(database.ConnectionString, "SELECT id FROM catalog.products", r => r.GetGuid(0));
        Assert.Equal(60, after.Count);
        Assert.Empty(before.Intersect(after)); // brand-new ids: the old rows are really gone
        Assert.Equal(60, await Count(database, "SELECT count(*) FROM platform.outbox_messages"));
        Assert.Equal(1, await Count(database, "SELECT min(id) FROM inventory.movements")); // RESTART IDENTITY
        Assert.Equal(1, await Count(database, "SELECT count(*) FROM platform.jobs WHERE type = 'KeepMe'"));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("production")]
    public async Task Production_is_refused_before_the_database_is_touched(string environment)
    {
        await using var database = await TempDatabase.CreateAsync();

        var result = await RunInEnvironmentAsync(database, environment, "seed");

        Assert.Equal(1, result.Code);
        Assert.Contains("Production", result.Err);
        Assert.True(await TestDb.ScalarAsync<bool>(database.ConnectionString, "SELECT to_regclass('catalog.products') IS NULL"),
            "The database must not even be migrated when seeding is refused.");
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--seed")]
    [InlineData("--seed", "abc")]
    [InlineData("--connection")]
    public async Task Bad_options_fail_with_the_usage_text_and_change_nothing(params string[] options)
    {
        await using var database = await TempDatabase.CreateAsync();

        var result = await RunAsync(database, ["seed", .. options]);

        Assert.Equal(1, result.Code);
        Assert.Contains("Usage: seed", result.Err);
        Assert.True(await TestDb.ScalarAsync<bool>(database.ConnectionString, "SELECT to_regclass('catalog.products') IS NULL"));
    }

    [Fact]
    public async Task A_bad_connection_string_fails_cleanly_without_leaking_the_password()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var code = await SeedCommand.TryRunAsync(
            ["seed", "--connection", "Host=127.0.0.1;Port=1;Database=x;Username=u;Password=secret-pw;Timeout=2"],
            stdout, stderr, environmentName: "Development");

        Assert.Equal(1, code);
        Assert.Contains("Seed failed", stderr.ToString());
        Assert.DoesNotContain("secret-pw", stderr.ToString() + stdout);
    }

    [Fact]
    public async Task The_same_random_seed_gives_the_same_catalog_and_a_different_seed_gives_a_different_one()
    {
        await using var a = await TempDatabase.CreateAsync();
        await using var b = await TempDatabase.CreateAsync();
        await using var c = await TempDatabase.CreateAsync();
        await RunAsync(a, "seed", "--seed", "42");
        await RunAsync(b, "seed", "--seed", "42");
        await RunAsync(c, "seed", "--seed", "43");

        var fingerprintA = await Fingerprint(a);
        Assert.Equal(fingerprintA, await Fingerprint(b));
        Assert.NotEqual(fingerprintA, await Fingerprint(c));
    }

    private static Task<(int? Code, string Out, string Err)> RunAsync(TempDatabase database, params string[] args) =>
        RunInEnvironmentAsync(database, "Development", args);

    private static async Task<(int? Code, string Out, string Err)> RunInEnvironmentAsync(TempDatabase database, string environment, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        string[] full = [.. args, "--connection", database.ConnectionString];
        var code = await SeedCommand.TryRunAsync(full, stdout, stderr, environmentName: environment);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private static Task<long> Count(TempDatabase database, string sql) => TestDb.ScalarAsync<long>(database.ConnectionString, sql);

    /// <summary>Everything that depends on the random seed but not on the clock.</summary>
    private static Task<string> Fingerprint(TempDatabase database) => TestDb.ScalarAsync<string>(database.ConnectionString,
        """
        SELECT string_agg(p.slug || ':' || p.sales_count || ':' ||
                 (SELECT count(*) FROM catalog.colours c WHERE c.product_id = p.id) || ':' ||
                 (SELECT min(v.price_minor) FROM catalog.variants v WHERE v.product_id = p.id) || ':' ||
                 (SELECT coalesce(sum(s.on_hand), 0) FROM inventory.stock s JOIN catalog.variants v ON v.id = s.variant_id WHERE v.product_id = p.id),
               ',' ORDER BY p.slug)
          FROM catalog.products p
        """);
}
