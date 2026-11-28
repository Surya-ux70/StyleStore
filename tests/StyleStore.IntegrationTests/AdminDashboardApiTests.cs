using System.Net;
using System.Text.Json;
using StyleStore.Identity.Domain;

namespace StyleStore.IntegrationTests;

/// <summary>GET /admin/dashboard: low stock and failed jobs now, later cards marked with their milestone.</summary>
[Collection(PostgresCollection.Name)]
public class AdminDashboardApiTests(PostgresFixture db)
{
    private const string Dashboard = "/api/v1/admin/dashboard";

    private async Task<Browser> SignedIn(AuthApi api, AdminRole role)
    {
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, role);
        var browser = api.NewBrowser();
        await browser.SignInAdminAsync(admin, api.Clock);
        return browser;
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"expected 200, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await Browser.ReadAsync(response);
    }

    [Fact]
    public async Task Every_admin_sees_low_stock_and_counts_and_only_owners_see_failed_jobs()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var merchandiser = await SignedIn(api, AdminRole.Merchandiser);
        var token = $"d{Guid.NewGuid():N}"[..10];
        var product = await Browser.ReadAsync(await merchandiser.PostAsync("/api/v1/admin/products", new { title = $"!Low {token}", productType = "shirt", attributes = new { fit = "Regular", material = "Cotton" } }));
        var id = product.GetProperty("id").GetString()!;
        var colour = (await Browser.ReadAsync(await merchandiser.PostAsync($"/api/v1/admin/products/{id}/colours", new { name = "Black", swatchHex = "#000000" }))).GetProperty("colours")[0].GetProperty("id").GetGuid();
        await Ok(await merchandiser.SendAsync(HttpMethod.Put, $"/api/v1/admin/products/{id}/variants", new { variants = new[] { new { colourId = colour, size = "M", priceMinor = 99900L, onHand = 1 } } }));
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE catalog.products SET status = 'active', published_at = now() WHERE id = @id::uuid", ("id", id));
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO platform.jobs (id, type, payload, status, attempts, max_attempts, run_after, last_error) VALUES (gen_random_uuid(), 'DashboardProbe', '{}', 'failed', 3, 3, now(), 'boom')");

        try
        {
            var seen = await Ok(await merchandiser.GetAsync(Dashboard));
            Assert.True(seen.GetProperty("lowStock").GetProperty("count").GetInt64() >= 1);
            var items = seen.GetProperty("lowStock").GetProperty("items").EnumerateArray().ToList();
            Assert.True(items.Count <= 8);
            Assert.Contains(items, i => i.GetProperty("productTitle").GetString() == $"!Low {token}" && i.GetProperty("available").GetInt32() == 1 && i.GetProperty("threshold").GetInt32() == 3);
            Assert.Equal(JsonValueKind.Null, seen.GetProperty("failedJobs").ValueKind);
            Assert.True(seen.GetProperty("products").GetProperty("active").GetInt64() >= 1);
            Assert.Equal(new[] { "orders_today", "orders_to_pack", "returns_to_inspect" },
                seen.GetProperty("comingSoon").EnumerateArray().Select(c => c.GetProperty("key").GetString()));
            Assert.Equal("M5", seen.GetProperty("comingSoon")[0].GetProperty("milestone").GetString());

            var owner = await Ok(await (await SignedIn(api, AdminRole.Owner)).GetAsync(Dashboard));
            var failed = owner.GetProperty("failedJobs");
            Assert.True(failed.GetProperty("count").GetInt64() >= 1);
            Assert.Contains(failed.GetProperty("byType").EnumerateArray(), t => t.GetProperty("type").GetString() == "DashboardProbe" && t.GetProperty("count").GetInt64() == 1);

            foreach (var role in new[] { AdminRole.Support, AdminRole.Fulfilment })
            {
                Assert.Equal(HttpStatusCode.OK, (await (await SignedIn(api, role)).GetAsync(Dashboard)).StatusCode);
            }

            Assert.Equal(HttpStatusCode.Unauthorized, (await api.NewBrowser().GetAsync(Dashboard)).StatusCode);
        }
        finally
        {
            await TestDb.ExecAsync(db.ConnectionString, "DELETE FROM platform.jobs WHERE type = 'DashboardProbe'");
        }
    }
}
