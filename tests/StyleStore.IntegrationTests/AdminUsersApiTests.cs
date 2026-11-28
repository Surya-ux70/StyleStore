using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Identity.Domain;
using StyleStore.Web;

namespace StyleStore.IntegrationTests;

/// <summary>Role-based access to the admin API, and the owner's Admin users operations.</summary>
[Collection(PostgresCollection.Name)]
public class AdminUsersApiTests(PostgresFixture db)
{
    private const string Users = "/api/v1/admin/users";

    private static async Task<JsonElement> Problem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"expected {(int)status} {code}, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        var body = await Browser.ReadAsync(response);
        Assert.Equal(code, body.GetProperty("code").GetString());
        return body;
    }

    private static string NewEmail() => $"invitee{Guid.NewGuid():N}@example.com";

    private async Task<(Browser Browser, TestAdmin Admin)> SignedIn(AuthApi api, AdminRole role)
    {
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, role);
        var browser = api.NewBrowser();
        await browser.SignInAdminAsync(admin, api.Clock);
        return (browser, admin);
    }

    // ---------- every admin endpoint declares a permission ----------

    [Fact]
    public async Task Every_admin_endpoint_outside_sign_in_declares_the_permission_it_needs()
    {
        await using var api = new AuthApi(db.ConnectionString);
        api.NewBrowser(); // starts the host so the endpoints exist

        var endpoints = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/v1/admin", StringComparison.Ordinal)
                        && !e.RoutePattern.RawText.StartsWith("/api/v1/admin/auth", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(endpoints);
        var missing = endpoints.Where(e => e.Metadata.GetMetadata<RequiredPermission>() is null).Select(e => e.DisplayName).ToList();
        Assert.True(missing.Count == 0, "Admin endpoints without RequirePermission: " + string.Join(", ", missing));
        Assert.All(endpoints, e => Assert.Contains(e.Metadata.GetMetadata<RequiredPermission>()!.Name, Permissions.All.Append(Permissions.AnyAdmin)));
    }

    // ---------- who may use Admin users ----------

    [Theory]
    [InlineData(AdminRole.Merchandiser)]
    [InlineData(AdminRole.Fulfilment)]
    [InlineData(AdminRole.Support)]
    public async Task Only_the_owner_may_manage_admins_every_other_role_gets_403(AdminRole role)
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (browser, _) = await SignedIn(api, role);
        var target = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, AdminRole.Support);

        await Problem(await browser.GetAsync(Users), HttpStatusCode.Forbidden, "FORBIDDEN");
        await Problem(await browser.PostAsync(Users, new { email = NewEmail(), role = "support" }), HttpStatusCode.Forbidden, "FORBIDDEN");
        await Problem(await browser.PatchAsync($"{Users}/{target.Id}", new { role = "owner" }), HttpStatusCode.Forbidden, "FORBIDDEN");
        await Problem(await browser.PostAsync($"{Users}/{target.Id}/reset-2fa"), HttpStatusCode.Forbidden, "FORBIDDEN");
        Assert.Equal("support", await TestDb.ScalarAsync<string>(db.ConnectionString, "SELECT role FROM identity.admin_users WHERE id = @id", ("id", target.Id)));
    }

    [Fact]
    public async Task Without_an_admin_session_it_is_401_and_a_customer_session_does_not_count()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var customer = api.NewBrowser();
        await customer.SignInAsync("+919" + Random.Shared.NextInt64(100_000_000, 999_999_999));

        await Problem(await api.NewBrowser().GetAsync(Users), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
        await Problem(await customer.GetAsync(Users), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task The_owner_sees_every_admin_without_any_secret()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, admin) = await SignedIn(api, AdminRole.Owner);

        var response = await owner.GetAsync(Users);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains(admin.Email, text);
        foreach (var secret in new[] { "password", "Hash", "totpSecret", "secret" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------- invite ----------

    [Fact]
    public async Task An_invited_admin_gets_a_link_chooses_a_password_and_must_set_up_two_factor()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, ownerAdmin) = await SignedIn(api, AdminRole.Owner);
        var email = NewEmail();

        var invite = await owner.PostAsync(Users, new { email = email.ToUpperInvariant(), role = "Merchandiser" });

        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        var created = await Browser.ReadAsync(invite);
        Assert.Equal(email, created.GetProperty("email").GetString());
        Assert.Equal("merchandiser", created.GetProperty("role").GetString());
        Assert.True(created.GetProperty("invitationPending").GetBoolean());
        Assert.False(created.GetProperty("totpEnabled").GetBoolean());
        var mail = Assert.Single(await AdminTestSupport.QueuedEmailsAsync(db.ConnectionString, email));
        Assert.Contains("/admin/accept-invite?token=", mail);
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM platform.audit_log WHERE action = 'admin.invited' AND actor = @a", ("a", $"admin:{ownerAdmin.Id}")));

        // The invitee chooses a password from the link, then signing in demands two-factor setup.
        var token = Regex.Match(mail, "token=([A-Za-z0-9_-]+)").Groups[1].Value;
        var invitee = api.NewBrowser();
        Assert.Equal(HttpStatusCode.NoContent, (await invitee.PostAsync("/api/v1/admin/auth/password/reset", new { token, password = "my own passphrase" })).StatusCode);
        var login = await Browser.ReadAsync(await invitee.PostAsync("/api/v1/admin/auth/login", new { email, password = "my own passphrase" }));
        Assert.True(login.GetProperty("needsTotpSetup").GetBoolean());
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'admin.invitation_accepted'  AND entity_id = @id", ("id", created.GetProperty("id").GetString())));
    }

    [Fact]
    public async Task Inviting_a_pending_invitee_again_resends_and_the_old_link_stops_working()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, _) = await SignedIn(api, AdminRole.Owner);
        var email = NewEmail();
        await owner.PostAsync(Users, new { email, role = "support" });

        var again = await owner.PostAsync(Users, new { email, role = "fulfilment" });

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("fulfilment", (await Browser.ReadAsync(again)).GetProperty("role").GetString());
        var mails = await AdminTestSupport.QueuedEmailsAsync(db.ConnectionString, email);
        Assert.Equal(2, mails.Count);
        var oldToken = Regex.Match(mails[0], "token=([A-Za-z0-9_-]+)").Groups[1].Value;
        await Problem(await api.NewBrowser().PostAsync("/api/v1/admin/auth/password/reset", new { token = oldToken, password = "my own passphrase" }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
    }

    [Theory]
    [InlineData("not-an-email", "support", "email")]
    [InlineData("", "support", "email")]
    [InlineData("valid@example.com", "boss", "role")]
    [InlineData("valid@example.com", "1", "role")]
    [InlineData("valid@example.com", null, "role")]
    public async Task Bad_invitations_are_refused_with_the_field_named(string email, string? role, string field)
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, _) = await SignedIn(api, AdminRole.Owner);

        var body = await Problem(await owner.PostAsync(Users, new { email, role }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");

        Assert.True(body.GetProperty("errors").TryGetProperty(field, out _));
    }

    [Fact]
    public async Task An_email_that_already_belongs_to_an_admin_cannot_be_invited()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, ownerAdmin) = await SignedIn(api, AdminRole.Owner);

        await Problem(await owner.PostAsync(Users, new { email = ownerAdmin.Email, role = "support" }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
    }

    // ---------- role and active changes ----------

    [Fact]
    public async Task A_role_change_takes_effect_on_the_admin_s_next_request()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, ownerAdmin) = await SignedIn(api, AdminRole.Owner);
        var (support, supportAdmin) = await SignedIn(api, AdminRole.Support);
        await Problem(await support.GetAsync(Users), HttpStatusCode.Forbidden, "FORBIDDEN");

        var changed = await owner.PatchAsync($"{Users}/{supportAdmin.Id}", new { role = "owner" });

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync(Users)).StatusCode); // same session, new rights
        var audit = (await TestDb.QueryAsync(db.ConnectionString,
            "SELECT actor, before ->> 'role', after ->> 'role' FROM platform.audit_log WHERE action = 'admin.updated' AND entity_id = @id",
            r => (r.GetString(0), r.GetString(1), r.GetString(2)), ("id", supportAdmin.Id.ToString()))).Single();
        Assert.Equal(($"admin:{ownerAdmin.Id}", "support", "owner"), audit);
    }

    [Fact]
    public async Task Disabling_an_admin_ends_their_sessions_and_blocks_sign_in_until_re_enabled()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, _) = await SignedIn(api, AdminRole.Owner);
        var (merch, merchAdmin) = await SignedIn(api, AdminRole.Merchandiser);

        Assert.Equal(HttpStatusCode.OK, (await owner.PatchAsync($"{Users}/{merchAdmin.Id}", new { isActive = false })).StatusCode);

        await Problem(await merch.GetAsync("/api/v1/admin/auth/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM identity.admin_sessions WHERE admin_user_id = @id AND revoked_at IS NOT NULL", ("id", merchAdmin.Id)));
        await Problem(await api.NewBrowser().PostAsync("/api/v1/admin/auth/login", new { email = merchAdmin.Email, password = merchAdmin.Password }), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");

        Assert.Equal(HttpStatusCode.OK, (await owner.PatchAsync($"{Users}/{merchAdmin.Id}", new { isActive = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.NewBrowser().PostAsync("/api/v1/admin/auth/login", new { email = merchAdmin.Email, password = merchAdmin.Password })).StatusCode);
    }

    [Fact]
    public async Task Nobody_can_change_their_own_role_or_disable_themselves()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, ownerAdmin) = await SignedIn(api, AdminRole.Owner);

        await Problem(await owner.PatchAsync($"{Users}/{ownerAdmin.Id}", new { role = "support" }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        await Problem(await owner.PatchAsync($"{Users}/{ownerAdmin.Id}", new { isActive = false }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        Assert.Equal(HttpStatusCode.OK, (await owner.PatchAsync($"{Users}/{ownerAdmin.Id}", new { role = "owner", isActive = true })).StatusCode); // no change is fine
    }

    [Fact]
    public async Task Two_owners_demoting_each_other_at_the_same_moment_leave_one_owner()
    {
        await using var api = new AuthApi(db.ConnectionString);
        // Make these two the only active owners for this test's purposes: count owners before and after.
        var (a, adminA) = await SignedIn(api, AdminRole.Owner);
        var (b, adminB) = await SignedIn(api, AdminRole.Owner);
        await TestDb.ExecAsync(db.ConnectionString,
            "UPDATE identity.admin_users SET is_active = false WHERE role = 'owner' AND id NOT IN (@a, @b)", ("a", adminA.Id), ("b", adminB.Id));

        var results = await Task.WhenAll(
            a.PatchAsync($"{Users}/{adminB.Id}", new { role = "support" }),
            b.PatchAsync($"{Users}/{adminA.Id}", new { role = "support" }));

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM identity.admin_users WHERE role = 'owner' AND is_active AND id IN (@a, @b)", ("a", adminA.Id), ("b", adminB.Id)));
    }

    [Theory]
    [InlineData("""{"email":"x@example.com"}""", "email")]
    [InlineData("""{"role":5}""", "role")]
    [InlineData("""{"isActive":"no"}""", "isActive")]
    [InlineData("""{"role":"boss"}""", "role")]
    [InlineData("""[]""", "body")]
    public async Task Bad_changes_are_refused_with_the_field_named(string json, string field)
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, _) = await SignedIn(api, AdminRole.Owner);
        var target = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, AdminRole.Support);

        var body = await Problem(await owner.PatchAsync($"{Users}/{target.Id}", json), HttpStatusCode.BadRequest, "VALIDATION_FAILED");

        Assert.True(body.GetProperty("errors").TryGetProperty(field, out _));
    }

    [Fact]
    public async Task An_unknown_admin_is_a_404()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, _) = await SignedIn(api, AdminRole.Owner);

        await Problem(await owner.PatchAsync($"{Users}/{Guid.NewGuid()}", new { role = "support" }), HttpStatusCode.NotFound, "NOT_FOUND");
        await Problem(await owner.PostAsync($"{Users}/{Guid.NewGuid()}/reset-2fa"), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    // ---------- reset two-factor ----------

    [Fact]
    public async Task Resetting_two_factor_ends_sessions_deletes_recovery_codes_and_forces_setup_at_the_next_sign_in()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, _) = await SignedIn(api, AdminRole.Owner);
        var (lostPhone, lostAdmin) = await SignedIn(api, AdminRole.Fulfilment);
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO identity.admin_recovery_codes (id, admin_user_id, code_hash) VALUES (gen_random_uuid(), @id, gen_random_bytes(32))", ("id", lostAdmin.Id));

        var response = await owner.PostAsync($"{Users}/{lostAdmin.Id}/reset-2fa");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((await Browser.ReadAsync(response)).GetProperty("totpEnabled").GetBoolean());
        await Problem(await lostPhone.GetAsync("/api/v1/admin/auth/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
        Assert.Equal(0, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM identity.admin_recovery_codes WHERE admin_user_id = @id", ("id", lostAdmin.Id)));
        var login = await Browser.ReadAsync(await api.NewBrowser().PostAsync("/api/v1/admin/auth/login", new { email = lostAdmin.Email, password = lostAdmin.Password }));
        Assert.True(login.GetProperty("needsTotpSetup").GetBoolean());
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'admin.two_factor_reset' AND entity_id = @id", ("id", lostAdmin.Id.ToString())));
    }

    [Fact]
    public async Task Admin_writes_need_a_CSRF_token()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (owner, _) = await SignedIn(api, AdminRole.Owner);

        await Problem(await owner.PostAsync(Users, new { email = NewEmail(), role = "support" }, csrf: false), HttpStatusCode.Forbidden, "FORBIDDEN");
    }
}
