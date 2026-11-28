using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Persistence;

namespace StyleStore.IntegrationTests;

[Collection(PostgresCollection.Name)]
public class HealthTests(PostgresFixture db)
{
    [Fact]
    public async Task Liveness_returns_ok_without_needing_a_database()
    {
        // Deliberately unreachable database: liveness must still be 200.
        await using var factory = new ApiFactory(UnreachableConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Readiness_is_ok_when_the_database_answers()
    {
        await using var factory = new ApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("ok", json.RootElement.GetProperty("database").GetString());
    }

    [Fact]
    public async Task Readiness_is_503_and_leaks_nothing_when_the_database_is_down()
    {
        await using var factory = new ApiFactory(UnreachableConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/health/ready");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("unavailable", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("down", json.RootElement.GetProperty("database").GetString());
        Assert.DoesNotContain("secret-pw", body);
        Assert.DoesNotContain("127.0.0.1", body);
    }

    [Fact]
    public async Task CommerceDbContext_resolves_and_connects()
    {
        await using var factory = new ApiFactory(db.ConnectionString);
        using var scope = factory.Services.CreateScope();

        var context = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();

        Assert.True(await context.Database.CanConnectAsync());
    }

    [Fact]
    public async Task Existing_catalog_ping_still_works()
    {
        await using var factory = new ApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/catalog/ping");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private const string UnreachableConnectionString =
        "Host=127.0.0.1;Port=1;Database=x;Username=u;Password=secret-pw;Timeout=2;Command Timeout=2";
}
