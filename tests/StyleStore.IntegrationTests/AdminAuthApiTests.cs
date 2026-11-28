using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Net.Http.Headers;
using StyleStore.Identity.Admin;
using StyleStore.Identity.Domain;

namespace StyleStore.IntegrationTests;

/// <summary>Admin sign-in over HTTP: password, forced authenticator setup, codes, recovery codes, lockout, sessions, reset.</summary>
[Collection(PostgresCollection.Name)]
public class AdminAuthApiTests(PostgresFixture db)
{
    private const string Admin = "/api/v1/admin/auth";

    private static async Task<JsonElement> Problem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"expected {(int)status} {code}, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        var body = await Browser.ReadAsync(response);
        Assert.Equal(code, body.GetProperty("code").GetString());
        return body;
    }

    // ---------- first sign-in: forced authenticator setup ----------

    [Fact]
    public async Task The_first_sign_in_forces_authenticator_setup_then_signs_in_with_a_safe_cookie()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, withTotp: false);
        var browser = api.NewBrowser();

        var login = await browser.PostAsync($"{Admin}/login", new { email = admin.Email.ToUpperInvariant(), password = admin.Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var challenge = await Browser.ReadAsync(login);
        Assert.True(challenge.GetProperty("needsTotpSetup").GetBoolean());
        var challengeId = challenge.GetProperty("challengeId").GetString();

        var setup = await Browser.ReadAsync(await browser.PostAsync($"{Admin}/totp/setup", new { challengeId }));
        var uri = setup.GetProperty("otpauthUri").GetString()!;
        var secret = Base32.Decode(setup.GetProperty("secret").GetString()!);
        Assert.Contains(Uri.EscapeDataString(admin.Email), uri);
        Assert.Contains("secret=" + setup.GetProperty("secret").GetString(), uri);
        var codes = setup.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToList();
        Assert.Equal(10, codes.Distinct().Count());

        var confirm = await browser.PostAsync($"{Admin}/totp/confirm", new { challengeId, code = Totp.Code(secret, Totp.StepAt(api.Clock.UtcNow)) });

        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        var me = (await Browser.ReadAsync(confirm)).GetProperty("admin");
        Assert.Equal(admin.Email, me.GetProperty("email").GetString());
        Assert.Equal("owner", me.GetProperty("role").GetString());
        Assert.Contains("admins.manage", me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));

        var cookie = Browser.SetCookie(confirm, "ss_admin")!;
        Assert.True(cookie.HttpOnly);
        Assert.Equal(SameSiteMode.Strict, cookie.SameSite);
        Assert.Equal(TimeSpan.FromHours(8), cookie.MaxAge);
        Assert.Equal(TimeSpan.FromDays(365), Browser.SetCookie(confirm, "ss_admin_device")!.MaxAge);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync($"{Admin}/me")).StatusCode);

        // The secret is stored encrypted, never as the raw bytes or the base32 text.
        var stored = await TestDb.ScalarAsync<byte[]>(db.ConnectionString, "SELECT totp_secret FROM identity.admin_users WHERE id = @id", ("id", admin.Id));
        Assert.DoesNotContain(Convert.ToHexString(secret), Convert.ToHexString(stored));
        Assert.Equal(2, await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM platform.audit_log WHERE entity_id = @id AND action IN ('admin.totp_enabled','admin.signed_in')", ("id", admin.Id.ToString())));
    }

    [Fact]
    public async Task An_admin_without_two_factor_cannot_reach_anything_until_setup_is_finished()
    {
        // M2 acceptance check.
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, withTotp: false);
        var browser = api.NewBrowser();
        var challengeId = await browser.LoginAsync(admin);

        // A correct password alone gives no session.
        await Problem(await browser.GetAsync($"{Admin}/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");

        // The challenge is not a session, even if someone puts it in the cookie.
        var sneaky = api.NewBrowser();
        sneaky.Cookies["ss_admin"] = challengeId;
        await Problem(await sneaky.GetAsync($"{Admin}/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");

        // Skipping setup and going straight to "verify" is refused; confirming before setup too.
        await Problem(await browser.PostAsync($"{Admin}/totp/verify", new { challengeId, code = "123456" }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        await Problem(await browser.PostAsync($"{Admin}/totp/confirm", new { challengeId, code = "123456" }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");

        // A wrong first code does not switch two-factor on or sign in.
        await browser.PostAsync($"{Admin}/totp/setup", new { challengeId });
        var wrong = await browser.PostAsync($"{Admin}/totp/confirm", new { challengeId, code = "000000" });
        Assert.Null(Browser.SetCookie(wrong, "ss_admin"));
        Assert.True(await TestDb.ScalarAsync<bool>(db.ConnectionString, "SELECT totp_confirmed_at IS NULL FROM identity.admin_users WHERE id = @id", ("id", admin.Id)));
        await Problem(await browser.GetAsync($"{Admin}/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Setup_can_be_repeated_until_confirmed_and_only_the_newest_secret_works()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, withTotp: false);
        var browser = api.NewBrowser();
        var challengeId = await browser.LoginAsync(admin);
        var first = Base32.Decode((await Browser.ReadAsync(await browser.PostAsync($"{Admin}/totp/setup", new { challengeId }))).GetProperty("secret").GetString()!);
        var second = Base32.Decode((await Browser.ReadAsync(await browser.PostAsync($"{Admin}/totp/setup", new { challengeId }))).GetProperty("secret").GetString()!);

        var withOld = await browser.PostAsync($"{Admin}/totp/confirm", new { challengeId, code = Totp.Code(first, Totp.StepAt(api.Clock.UtcNow)) });
        var withNew = await browser.PostAsync($"{Admin}/totp/confirm", new { challengeId, code = Totp.Code(second, Totp.StepAt(api.Clock.UtcNow)) });

        await Problem(withOld, HttpStatusCode.BadRequest, "OTP_INVALID");
        Assert.Equal(HttpStatusCode.OK, withNew.StatusCode);
        Assert.Equal(10, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM identity.admin_recovery_codes WHERE admin_user_id = @id", ("id", admin.Id)));
    }

    // ---------- later sign-ins ----------

    [Fact]
    public async Task A_code_signs_in_once_and_the_same_code_cannot_be_replayed()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var code = admin.CodeAt(api.Clock.UtcNow);

        var first = api.NewBrowser();
        var challenge1 = await first.LoginAsync(admin);
        Assert.False((await Browser.ReadAsync(await first.PostAsync($"{Admin}/login", new { email = admin.Email, password = admin.Password }))).GetProperty("needsTotpSetup").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await first.PostAsync($"{Admin}/totp/verify", new { challengeId = challenge1, code })).StatusCode);

        var second = api.NewBrowser();
        var challenge2 = await second.LoginAsync(admin);
        await Problem(await second.PostAsync($"{Admin}/totp/verify", new { challengeId = challenge2, code }), HttpStatusCode.BadRequest, "OTP_INVALID");

        api.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.OK, (await second.PostAsync($"{Admin}/totp/verify", new { challengeId = challenge2, code = admin.CodeAt(api.Clock.UtcNow) })).StatusCode);
    }

    [Fact]
    public async Task The_same_code_sent_on_two_challenges_at_once_signs_in_only_once()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var a = api.NewBrowser();
        var b = api.NewBrowser();
        var ca = await a.LoginAsync(admin);
        var cb = await b.LoginAsync(admin);
        var code = admin.CodeAt(api.Clock.UtcNow);

        var results = await Task.WhenAll(
            a.PostAsync($"{Admin}/totp/verify", new { challengeId = ca, code }),
            b.PostAsync($"{Admin}/totp/verify", new { challengeId = cb, code }));

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
    }

    [Fact]
    public async Task A_recovery_code_works_once_in_any_case_with_or_without_the_dash()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, withTotp: false);
        var browser = api.NewBrowser();
        var setupChallenge = await browser.LoginAsync(admin);
        var setup = await Browser.ReadAsync(await browser.PostAsync($"{Admin}/totp/setup", new { challengeId = setupChallenge }));
        var secret = Base32.Decode(setup.GetProperty("secret").GetString()!);
        var recovery = setup.GetProperty("recoveryCodes")[0].GetString()!;
        await browser.PostAsync($"{Admin}/totp/confirm", new { challengeId = setupChallenge, code = Totp.Code(secret, Totp.StepAt(api.Clock.UtcNow)) });

        var lostPhone = api.NewBrowser();
        var challenge = await lostPhone.LoginAsync(admin);
        var used = await lostPhone.PostAsync($"{Admin}/totp/verify", new { challengeId = challenge, code = recovery.Replace("-", "").ToUpperInvariant() });

        Assert.Equal(HttpStatusCode.OK, used.StatusCode);
        Assert.Equal(9, (await Browser.ReadAsync(used)).GetProperty("recoveryCodesLeft").GetInt32());
        var again = api.NewBrowser();
        await Problem(await again.PostAsync($"{Admin}/totp/verify", new { challengeId = await again.LoginAsync(admin), code = recovery }), HttpStatusCode.BadRequest, "OTP_INVALID");
    }

    [Fact]
    public async Task A_challenge_works_once_and_expires_after_ten_minutes()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var browser = api.NewBrowser();
        var used = await browser.LoginAsync(admin);
        await browser.PostAsync($"{Admin}/totp/verify", new { challengeId = used, code = admin.CodeAt(api.Clock.UtcNow) });
        api.Clock.Advance(TimeSpan.FromSeconds(30));
        await Problem(await browser.PostAsync($"{Admin}/totp/verify", new { challengeId = used, code = admin.CodeAt(api.Clock.UtcNow) }), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");

        var stale = await browser.LoginAsync(admin);
        api.Clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        await Problem(await browser.PostAsync($"{Admin}/totp/verify", new { challengeId = stale, code = admin.CodeAt(api.Clock.UtcNow) }), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
        await Problem(await browser.PostAsync($"{Admin}/totp/verify", new { challengeId = "not-a-real-challenge-token-at-all", code = "123456" }), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
    }

    // ---------- wrong passwords, lockout ----------

    [Fact]
    public async Task Wrong_password_unknown_email_disabled_and_invited_admins_all_get_the_same_answer()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var real = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var disabled = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, active: false);
        var invited = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, withPassword: false, withTotp: false);
        var browser = api.NewBrowser();

        var answers = new List<string>();
        foreach (var (email, password) in new[]
        {
            (real.Email, "wrong password entirely"),
            ("nobody-here@example.com", AdminTestSupport.Password),
            (disabled.Email, AdminTestSupport.Password),
            (invited.Email, AdminTestSupport.Password),
        })
        {
            var body = await Problem(await browser.PostAsync($"{Admin}/login", new { email, password }), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
            answers.Add(body.GetProperty("title").GetString()!);
        }

        Assert.Single(answers.Distinct());
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_for_15_minutes_even_against_the_right_password()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var browser = api.NewBrowser();
        for (var i = 0; i < 4; i++)
        {
            await Problem(await browser.PostAsync($"{Admin}/login", new { email = admin.Email, password = "wrong password " + i }), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
        }

        var fifth = await browser.PostAsync($"{Admin}/login", new { email = admin.Email, password = "wrong password 5" });
        await Problem(fifth, HttpStatusCode.TooManyRequests, "ACCOUNT_LOCKED");
        Assert.Equal("900", fifth.Headers.GetValues("Retry-After").Single());

        await Problem(await browser.PostAsync($"{Admin}/login", new { email = admin.Email, password = admin.Password }), HttpStatusCode.TooManyRequests, "ACCOUNT_LOCKED");

        api.Clock.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync($"{Admin}/login", new { email = admin.Email, password = admin.Password })).StatusCode);
    }

    [Fact]
    public async Task Five_wrong_codes_also_lock_the_account_and_void_open_challenges()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var browser = api.NewBrowser();
        var wrong = admin.CodeAt(api.Clock.UtcNow) == "000000" ? "111111" : "000000";
        var open = await browser.LoginAsync(admin);

        for (var left = 4; left >= 1; left--)
        {
            var miss = await Problem(await browser.PostAsync($"{Admin}/totp/verify", new { challengeId = await browser.LoginAsync(admin), code = wrong }), HttpStatusCode.BadRequest, "OTP_INVALID");
            Assert.Equal(left, miss.GetProperty("attemptsLeft").GetInt32());
        }

        await Problem(await browser.PostAsync($"{Admin}/totp/verify", new { challengeId = await browser.LoginAsync(admin), code = wrong }), HttpStatusCode.TooManyRequests, "ACCOUNT_LOCKED");
        await Problem(await browser.PostAsync($"{Admin}/totp/verify", new { challengeId = open, code = admin.CodeAt(api.Clock.UtcNow) }), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'admin.locked' AND entity_id = @id", ("id", admin.Id.ToString())));
    }

    // ---------- sessions ----------

    [Fact]
    public async Task A_session_ends_after_30_idle_minutes_and_after_8_hours_however_busy()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);

        var idle = api.NewBrowser();
        await idle.SignInAdminAsync(admin, api.Clock);
        api.Clock.Advance(TimeSpan.FromMinutes(29));
        Assert.Equal(HttpStatusCode.OK, (await idle.GetAsync($"{Admin}/me")).StatusCode);
        api.Clock.Advance(TimeSpan.FromMinutes(31));
        await Problem(await idle.GetAsync($"{Admin}/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");

        var busy = api.NewBrowser();
        await busy.SignInAdminAsync(admin, api.Clock);
        for (var i = 0; i < 23; i++)
        {
            api.Clock.Advance(TimeSpan.FromMinutes(20));
            Assert.Equal(HttpStatusCode.OK, (await busy.GetAsync($"{Admin}/me")).StatusCode); // 7h40m of steady use
        }

        api.Clock.Advance(TimeSpan.FromMinutes(21));
        await Problem(await busy.GetAsync($"{Admin}/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Logging_out_kills_the_session_even_for_a_copied_cookie()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var browser = api.NewBrowser();
        await browser.SignInAdminAsync(admin, api.Clock);
        var copy = api.NewBrowser();
        copy.Cookies["ss_admin"] = browser.Cookies["ss_admin"];

        var response = await browser.PostAsync($"{Admin}/logout");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.DoesNotContain("ss_admin", browser.Cookies.Keys);
        await Problem(await copy.GetAsync($"{Admin}/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Customer_and_admin_cookies_are_not_interchangeable()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var adminBrowser = api.NewBrowser();
        await adminBrowser.SignInAdminAsync(admin, api.Clock);
        var customer = api.NewBrowser();
        await customer.SignInAsync("+919" + Random.Shared.NextInt64(100_000_000, 999_999_999));

        var customerAsAdmin = api.NewBrowser();
        customerAsAdmin.Cookies["ss_admin"] = customer.Cookies["ss_session"];
        var adminAsCustomer = api.NewBrowser();
        adminAsCustomer.Cookies["ss_session"] = adminBrowser.Cookies["ss_admin"];

        await Problem(await customerAsAdmin.GetAsync($"{Admin}/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
        await Problem(await adminAsCustomer.GetAsync("/api/v1/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
        await Problem(await customer.GetAsync($"{Admin}/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Disabling_an_admin_ends_their_session_at_once()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var browser = api.NewBrowser();
        await browser.SignInAdminAsync(admin, api.Clock);

        await TestDb.ExecAsync(db.ConnectionString, "UPDATE identity.admin_users SET is_active = false WHERE id = @id", ("id", admin.Id));

        await Problem(await browser.GetAsync($"{Admin}/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Me_lists_the_role_s_permissions()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var support = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, AdminRole.Support);
        var browser = api.NewBrowser();
        await browser.SignInAdminAsync(support, api.Clock);

        var me = await Browser.ReadAsync(await browser.GetAsync($"{Admin}/me"));

        Assert.Equal("support", me.GetProperty("role").GetString());
        Assert.Equal(
            new[] { "customers.read", "orders.notes", "orders.read", "returns.create" },
            me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
    }

    // ---------- new-device email ----------

    [Fact]
    public async Task A_sign_in_from_a_new_browser_is_emailed_but_the_first_browser_and_known_browsers_are_not()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var laptop = api.NewBrowser();

        await laptop.SignInAdminAsync(admin, api.Clock);
        Assert.Empty(await AdminTestSupport.QueuedEmailsAsync(db.ConnectionString, admin.Email)); // the very first browser

        await laptop.PostAsync($"{Admin}/logout");
        await laptop.SignInAdminAsync(admin, api.Clock);
        Assert.Empty(await AdminTestSupport.QueuedEmailsAsync(db.ConnectionString, admin.Email)); // known browser

        await api.NewBrowser().SignInAdminAsync(admin, api.Clock);
        var email = Assert.Single(await AdminTestSupport.QueuedEmailsAsync(db.ConnectionString, admin.Email));
        Assert.Contains("New sign-in to StyleStore admin", email);
    }

    // ---------- forgot and reset password ----------

    private static string TokenFrom(string emailPayload) =>
        Regex.Match(emailPayload, "token=([A-Za-z0-9_-]+)").Groups[1].Value;

    [Fact]
    public async Task Forgot_password_answers_the_same_for_anyone_and_emails_a_link_only_to_real_admins()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var browser = api.NewBrowser();

        var unknown = await browser.PostAsync($"{Admin}/password/forgot", new { email = "nobody-at-all@example.com" });
        var real = await browser.PostAsync($"{Admin}/password/forgot", new { email = admin.Email });
        var again = await browser.PostAsync($"{Admin}/password/forgot", new { email = admin.Email });

        Assert.Equal(HttpStatusCode.Accepted, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, real.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        var email = Assert.Single(await AdminTestSupport.QueuedEmailsAsync(db.ConnectionString, admin.Email)); // a second request within 2 minutes sends nothing
        Assert.Contains("/admin/reset-password?token=", email);
        Assert.Empty(await AdminTestSupport.QueuedEmailsAsync(db.ConnectionString, "nobody-at-all@example.com"));
    }

    [Fact]
    public async Task A_reset_link_sets_a_new_password_once_ends_sessions_and_clears_a_lock()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var session = api.NewBrowser();
        await session.SignInAdminAsync(admin, api.Clock);
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE identity.admin_users SET locked_until = now() + interval '1 hour' WHERE id = @id", ("id", admin.Id));
        var browser = api.NewBrowser();
        await browser.PostAsync($"{Admin}/password/forgot", new { email = admin.Email });
        var token = TokenFrom((await AdminTestSupport.QueuedEmailsAsync(db.ConnectionString, admin.Email)).Single());
        const string newPassword = "a brand new passphrase";

        var weak = await browser.PostAsync($"{Admin}/password/reset", new { token, password = "short" });
        var body = await Problem(weak, HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        Assert.True(body.GetProperty("errors").TryGetProperty("password", out _));

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync($"{Admin}/password/reset", new { token, password = newPassword })).StatusCode);

        await Problem(await session.GetAsync($"{Admin}/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED"); // old sessions are gone
        await Problem(await browser.PostAsync($"{Admin}/login", new { email = admin.Email, password = admin.Password }), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync($"{Admin}/login", new { email = admin.Email, password = newPassword })).StatusCode); // and the lock is cleared
        var reused = await Problem(await browser.PostAsync($"{Admin}/password/reset", new { token, password = "yet another passphrase" }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        Assert.True(reused.GetProperty("errors").TryGetProperty("token", out _));
    }

    [Fact]
    public async Task A_reset_link_expires_after_30_minutes()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var browser = api.NewBrowser();
        await browser.PostAsync($"{Admin}/password/forgot", new { email = admin.Email });
        var token = TokenFrom((await AdminTestSupport.QueuedEmailsAsync(db.ConnectionString, admin.Email)).Single());

        api.Clock.Advance(TimeSpan.FromMinutes(31));

        await Problem(await browser.PostAsync($"{Admin}/password/reset", new { token, password = "a brand new passphrase" }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
    }

    // ---------- protections around the endpoints ----------

    [Fact]
    public async Task Admin_sign_in_needs_a_CSRF_token_and_has_its_own_stricter_rate_limit()
    {
        await using var api = new AuthApi(db.ConnectionString, settings: new() { ["RateLimit:AuthPermitPerMinute"] = "3" });
        var browser = api.NewBrowser();

        await Problem(await browser.PostAsync($"{Admin}/login", new { email = "a@b.com", password = "x" }, csrf: false), HttpStatusCode.Forbidden, "FORBIDDEN");
        for (var i = 0; i < 2; i++)
        {
            await browser.PostAsync($"{Admin}/login", new { email = "a@b.com", password = "wrong password here" });
        }

        await Problem(await browser.PostAsync($"{Admin}/login", new { email = "a@b.com", password = "wrong password here" }), HttpStatusCode.TooManyRequests, "RATE_LIMITED");
    }

    [Theory]
    [InlineData("""{"password":"x"}""")]
    [InlineData("""{"email":"a@b.com"}""")]
    [InlineData("""{}""")]
    public async Task Login_without_email_or_password_is_a_validation_problem(string json)
    {
        await using var api = new AuthApi(db.ConnectionString);

        await Problem(await api.NewBrowser().PostAsync($"{Admin}/login", json), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
    }
}
