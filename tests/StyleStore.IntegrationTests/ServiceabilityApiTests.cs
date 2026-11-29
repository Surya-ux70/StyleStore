using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StyleStore.Migrations;
using StyleStore.SharedKernel;
using StyleStore.Shipping.Serviceability;

namespace StyleStore.IntegrationTests;

/// <summary>GET /api/v1/shipping/serviceability: the product page's pincode check, cached in shipping.pincodes for 24 hours.</summary>
public class ServiceabilityApiTests
{
    /// <summary>Counts lookups and can be switched off to act like a provider outage.</summary>
    private sealed class CountingProvider : IServiceabilityProvider
    {
        private int _calls;

        public int Calls => _calls;

        public bool Down { get; set; }

        public Task<ProviderAnswer?> CheckAsync(string pincode, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            return Down
                ? throw new ShippingProviderUnavailableException("provider down")
                : Task.FromResult(FakeServiceabilityProvider.Answer(pincode));
        }
    }

    private sealed class Api : IAsyncDisposable
    {
        private readonly TempDatabase _database;
        private readonly ApiFactory _root;
        private readonly WebApplicationFactory<Program> _factory;

        private Api(TempDatabase database)
        {
            _database = database;
            _root = new ApiFactory(database.ConnectionString);
            _factory = _root.WithWebHostBuilder(b => b.ConfigureServices(s =>
            {
                s.RemoveAll<IClock>();
                s.AddSingleton<IClock>(Clock);
                s.RemoveAll<IServiceabilityProvider>();
                s.AddSingleton<IServiceabilityProvider>(Provider);
            }));
            Client = _factory.CreateClient();
        }

        public FakeClock Clock { get; } = new() { UtcNow = new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero) };

        public CountingProvider Provider { get; } = new();

        public HttpClient Client { get; }

        public string ConnectionString => _database.ConnectionString;

        public static async Task<Api> CreateAsync()
        {
            var database = await TempDatabase.CreateAsync();
            await using (var context = CommerceDbContextFactory.Create(database.ConnectionString))
            {
                await context.Database.MigrateAsync();
            }

            return new Api(database);
        }

        public async Task<(HttpStatusCode Status, JsonElement Body)> Check(string? pincode)
        {
            var path = "/api/v1/shipping/serviceability" + (pincode is null ? "" : "?pincode=" + Uri.EscapeDataString(pincode));
            var response = await Client.GetAsync(path);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return (response.StatusCode, doc.RootElement.Clone());
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _factory.DisposeAsync();
            await _root.DisposeAsync();
            await _database.DisposeAsync();
        }
    }

    [Fact]
    public async Task A_serviceable_pincode_returns_delivery_dates_cod_city_and_state_and_is_saved()
    {
        await using var api = await Api.CreateAsync();

        var (status, body) = await api.Check("560001");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("560001", body.GetProperty("pincode").GetString());
        Assert.True(body.GetProperty("serviceable").GetBoolean());
        Assert.True(body.GetProperty("cod").GetBoolean());
        Assert.Equal("2026-12-03", body.GetProperty("etaFrom").GetString()); // 11:30 IST on 1 December + 2 days
        Assert.Equal("2026-12-04", body.GetProperty("etaTo").GetString());
        Assert.Equal("Bengaluru", body.GetProperty("city").GetString());
        Assert.Equal("Karnataka", body.GetProperty("state").GetString());
        Assert.Equal("KA", body.GetProperty("stateCode").GetString());

        var saved = await TestDb.QueryAsync(api.ConnectionString,
            "SELECT city, state_code, serviceable, cod, eta_days_min, eta_days_max, refreshed_at FROM shipping.pincodes WHERE pincode = '560001'",
            r => (r.GetString(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3), r.GetInt32(4), r.GetInt32(5), r.GetFieldValue<DateTimeOffset>(6)));
        Assert.Equal(("Bengaluru", "KA", true, true, 2, 3, api.Clock.UtcNow), saved.Single());
    }

    [Fact]
    public async Task A_saved_answer_is_used_for_24_hours_then_refreshed()
    {
        await using var api = await Api.CreateAsync();
        await api.Check("110001");

        api.Clock.Advance(TimeSpan.FromHours(23));
        var (_, later) = await api.Check("110001");
        Assert.Equal(1, api.Provider.Calls);
        Assert.Equal("2026-12-04", later.GetProperty("etaFrom").GetString()); // dates move with today, not with the saved row

        api.Clock.Advance(TimeSpan.FromHours(2));
        await api.Check("110001");
        Assert.Equal(2, api.Provider.Calls);
        Assert.Equal(api.Clock.UtcNow.UtcDateTime, await TestDb.ScalarAsync<DateTime>(api.ConnectionString, "SELECT refreshed_at FROM shipping.pincodes WHERE pincode = '110001'"));
    }

    [Fact]
    public async Task Refreshing_keeps_the_rto_rate()
    {
        await using var api = await Api.CreateAsync();
        await api.Check("400001");
        await TestDb.ExecAsync(api.ConnectionString, "UPDATE shipping.pincodes SET rto_rate = 12.50 WHERE pincode = '400001'");

        api.Clock.Advance(TimeSpan.FromDays(2));
        await api.Check("400001");

        Assert.Equal(12.50m, await TestDb.ScalarAsync<decimal>(api.ConnectionString, "SELECT rto_rate FROM shipping.pincodes WHERE pincode = '400001'"));
    }

    [Fact]
    public async Task When_the_provider_is_down_a_stale_answer_still_serves_and_with_none_the_answer_is_503()
    {
        await using var api = await Api.CreateAsync();
        await api.Check("560001");
        api.Clock.Advance(TimeSpan.FromDays(3));
        api.Provider.Down = true;

        var (staleStatus, stale) = await api.Check("560001");
        var (missingStatus, missing) = await api.Check("600001");

        Assert.Equal(HttpStatusCode.OK, staleStatus);
        Assert.True(stale.GetProperty("serviceable").GetBoolean());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, missingStatus);
        Assert.Equal("SHIPPING_UNAVAILABLE", missing.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("350001")] // not a postal area
    [InlineData("901234")] // Army Postal Service
    public async Task Unknown_or_unserviceable_pincodes_answer_no_without_dates(string pincode)
    {
        await using var api = await Api.CreateAsync();

        var (status, body) = await api.Check(pincode);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body.GetProperty("serviceable").GetBoolean());
        Assert.False(body.GetProperty("cod").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("etaFrom").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("etaTo").ValueKind);
        Assert.Equal(1L, await TestDb.ScalarAsync<long>(api.ConnectionString, "SELECT count(*) FROM shipping.pincodes WHERE NOT serviceable"));
    }

    [Fact]
    public async Task A_pincode_without_cod_says_so()
    {
        await using var api = await Api.CreateAsync();

        var (_, body) = await api.Check("560099");

        Assert.True(body.GetProperty("serviceable").GetBoolean());
        Assert.False(body.GetProperty("cod").GetBoolean());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("56001")]
    [InlineData("012345")]
    [InlineData("abcdef")]
    [InlineData("5600011")]
    public async Task A_malformed_pincode_is_a_validation_problem_and_the_provider_is_not_asked(string? pincode)
    {
        await using var api = await Api.CreateAsync();

        var (status, body) = await api.Check(pincode);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("VALIDATION_FAILED", body.GetProperty("code").GetString());
        Assert.Equal("Enter a 6-digit pincode.", body.GetProperty("errors").GetProperty("pincode")[0].GetString());
        Assert.Equal(0, api.Provider.Calls);
    }

    [Fact]
    public async Task Spaces_around_the_pincode_are_ignored()
    {
        await using var api = await Api.CreateAsync();

        var (status, body) = await api.Check(" 560001 ");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("560001", body.GetProperty("pincode").GetString());
    }

    [Fact]
    public async Task Two_shoppers_checking_a_new_pincode_at_once_both_get_an_answer()
    {
        await using var api = await Api.CreateAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => api.Check("700001")));

        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.Status));
        Assert.Equal(1L, await TestDb.ScalarAsync<long>(api.ConnectionString, "SELECT count(*) FROM shipping.pincodes"));
    }

    [Fact]
    public async Task The_database_refuses_a_malformed_pincode()
    {
        await using var api = await Api.CreateAsync();

        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => TestDb.ExecAsync(api.ConnectionString,
            "INSERT INTO shipping.pincodes (pincode, serviceable, cod, refreshed_at) VALUES ('012345', false, false, now())"));
    }
}
