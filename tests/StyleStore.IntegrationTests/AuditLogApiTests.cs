using System.Net;
using System.Text.Json;
using StyleStore.Identity.Domain;

namespace StyleStore.IntegrationTests;

/// <summary>The owner's audit log: what admin actions recorded, filtered and paged.</summary>
[Collection(PostgresCollection.Name)]
public class AuditLogApiTests(PostgresFixture db)
{
    private const string Log = "/api/v1/admin/audit-log";

    private async Task<(Browser Owner, TestAdmin OwnerAdmin, TestAdmin Target)> SetUpAsync(AuthApi api)
    {
        var ownerAdmin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var owner = api.NewBrowser();
        await owner.SignInAdminAsync(ownerAdmin, api.Clock);
        var target = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, AdminRole.Support);

        // Three audited changes to the same admin.
        await owner.PatchAsync($"/api/v1/admin/users/{target.Id}", new { role = "fulfilment" });
        await owner.PatchAsync($"/api/v1/admin/users/{target.Id}", new { role = "merchandiser" });
        await owner.PostAsync($"/api/v1/admin/users/{target.Id}/reset-2fa");
        return (owner, ownerAdmin, target);
    }

    private static List<JsonElement> Items(JsonElement page) => page.GetProperty("items").EnumerateArray().ToList();

    [Fact]
    public async Task The_owner_sees_who_did_what_newest_first_with_before_and_after()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, ownerAdmin, target) = await SetUpAsync(api);

        var page = await Browser.ReadAsync(await owner.GetAsync($"{Log}?entity=admin_user&entityId={target.Id}"));

        var items = Items(page);
        Assert.Equal(new[] { "admin.two_factor_reset", "admin.updated", "admin.updated" }, items.Select(i => i.GetProperty("action").GetString()));
        Assert.All(items, i =>
        {
            Assert.Equal($"admin:{ownerAdmin.Id}", i.GetProperty("actor").GetString());
            Assert.Equal(ownerAdmin.Email, i.GetProperty("actorEmail").GetString());
        });
        var firstChange = items[2];
        Assert.Equal("support", firstChange.GetProperty("before").GetProperty("role").GetString());
        Assert.Equal("fulfilment", firstChange.GetProperty("after").GetProperty("role").GetString());
        Assert.True(items.Select(i => i.GetProperty("id").GetInt64()).SequenceEqual(items.Select(i => i.GetProperty("id").GetInt64()).OrderDescending()));
    }

    [Fact]
    public async Task Filters_narrow_by_action_and_by_actor_id_or_email()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, ownerAdmin, target) = await SetUpAsync(api);

        var byAction = Items(await Browser.ReadAsync(await owner.GetAsync($"{Log}?action=admin.updated&entityId={target.Id}")));
        var byId = Items(await Browser.ReadAsync(await owner.GetAsync($"{Log}?actor=admin:{ownerAdmin.Id}&entityId={target.Id}")));
        var byEmail = Items(await Browser.ReadAsync(await owner.GetAsync($"{Log}?actor={Uri.EscapeDataString(ownerAdmin.Email.ToUpperInvariant())}&entityId={target.Id}")));
        var nobody = Items(await Browser.ReadAsync(await owner.GetAsync($"{Log}?actor=admin:{Guid.NewGuid()}")));

        Assert.Equal(2, byAction.Count);
        Assert.Equal(3, byId.Count);
        Assert.Equal(3, byEmail.Count);
        Assert.Empty(nobody);
    }

    [Fact]
    public async Task Pages_follow_the_cursor_without_repeats()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, _, target) = await SetUpAsync(api);

        var first = await Browser.ReadAsync(await owner.GetAsync($"{Log}?entityId={target.Id}&limit=2"));
        var cursor = first.GetProperty("nextCursor").GetString();
        var second = await Browser.ReadAsync(await owner.GetAsync($"{Log}?entityId={target.Id}&limit=2&cursor={cursor}"));

        Assert.Equal(2, Items(first).Count);
        Assert.Single(Items(second));
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
        Assert.Empty(Items(first).Select(i => i.GetProperty("id").GetInt64()).Intersect(Items(second).Select(i => i.GetProperty("id").GetInt64())));
    }

    [Fact]
    public async Task A_date_range_keeps_only_entries_inside_it()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, _, target) = await SetUpAsync(api);
        var tomorrow = api.Clock.UtcNow.AddDays(1).ToString("yyyy-MM-dd");

        var future = Items(await Browser.ReadAsync(await owner.GetAsync($"{Log}?entityId={target.Id}&from={tomorrow}")));
        var past = Items(await Browser.ReadAsync(await owner.GetAsync($"{Log}?entityId={target.Id}&to={tomorrow}")));

        Assert.Empty(future);
        Assert.Equal(3, past.Count);
    }

    [Theory]
    [InlineData("limit=0", "limit")]
    [InlineData("limit=abc", "limit")]
    [InlineData("cursor=xyz", "cursor")]
    [InlineData("from=yesterday", "from")]
    public async Task Bad_parameters_are_a_validation_problem(string query, string field)
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, _, _) = await SetUpAsync(api);

        var response = await owner.GetAsync($"{Log}?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await Browser.ReadAsync(response)).GetProperty("errors").TryGetProperty(field, out _));
    }

    [Theory]
    [InlineData(AdminRole.Merchandiser)]
    [InlineData(AdminRole.Fulfilment)]
    [InlineData(AdminRole.Support)]
    public async Task Only_the_owner_can_read_the_audit_log(AdminRole role)
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, role);
        var browser = api.NewBrowser();
        await browser.SignInAdminAsync(admin, api.Clock);

        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(Log)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.NewBrowser().GetAsync(Log)).StatusCode);
    }
}
