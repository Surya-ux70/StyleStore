using System.Globalization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace StyleStore.IntegrationTests;

/// <summary>
/// Boots the real API in-process against the given PostgreSQL connection string. Response caching is off unless
/// asked for (<paramref name="cacheSeconds"/>), so tests that change data and read it back see the change at once.
/// </summary>
public sealed class ApiFactory(string connectionString, int cacheSeconds = 0, int? permitPerMinute = null) : WebApplicationFactory<Program>
{
    static ApiFactory()
    {
        // Stops Program.cs from loading the developer's .env into the test process.
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Testing");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = connectionString,
                ["Auth:OtpHmacKey"] = "test-only-otp-key-0123456789-abcdefghijklmnopqrstuvwxyz",
                ["Jobs:FacetDebounceSeconds"] = "0",
                ["Caching:PublicSeconds"] = cacheSeconds.ToString(CultureInfo.InvariantCulture),
                ["RateLimit:PermitPerMinute"] = (permitPerMinute ?? 100_000).ToString(CultureInfo.InvariantCulture),
                ["RateLimit:AuthPermitPerMinute"] = (permitPerMinute ?? 100_000).ToString(CultureInfo.InvariantCulture),
                ["RateLimit:CheckoutPermitPerMinute"] = "100000",
                ["RateLimit:CartPermitPerMinute"] = "100000",
                ["Auth:TotpEncryptionKey"] = "dGVzdC1vbmx5LXRvdHAta2V5LTAxMjM0NTY3ODlhYmM=",
            }));
    }
}
