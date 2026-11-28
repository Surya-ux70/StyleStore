using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using StyleStore.SharedKernel;

namespace StyleStore.IntegrationTests;

/// <summary>The customer sign-in flow over HTTP: CSRF, OTP, sessions, /me and logout, with a fake clock and fake SMS.</summary>
[Collection(PostgresCollection.Name)]
public class AuthApiTests(PostgresFixture db)
{
    private const string Auth = "/api/v1/auth";

    private static string NewPhone() => "+919" + Random.Shared.NextInt64(100_000_000, 999_999_999);

    private Task<long> Count(string sql, params (string, object?)[] p) => TestDb.ScalarAsync<long>(db.ConnectionString, sql, p);

    private static async Task<JsonElement> Problem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await Browser.ReadAsync(response);
        Assert.Equal(code, body.GetProperty("code").GetString());
        Assert.Equal((int)status, body.GetProperty("status").GetInt32());
        return body;
    }

    // ---------- CSRF ----------

    [Fact]
    public async Task The_csrf_endpoint_gives_a_token_sets_an_HttpOnly_cookie_and_is_never_cached()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();

        var response = await browser.GetAsync($"{Auth}/csrf");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var token = (await Browser.ReadAsync(response)).GetProperty("token").GetString();
        var cookie = Browser.SetCookie(response, "ss_csrf")!;
        Assert.Equal(token, cookie.Value.Value);
        Assert.True(cookie.HttpOnly);
        Assert.Equal(SameSiteMode.Lax, cookie.SameSite);

        // The same browser gets the same token back; a planted cookie is replaced by a genuine one.
        Assert.Equal(token, (await Browser.ReadAsync(await browser.GetAsync($"{Auth}/csrf"))).GetProperty("token").GetString());
        browser.Cookies["ss_csrf"] = "forged.forged";
        var fresh = (await Browser.ReadAsync(await browser.GetAsync($"{Auth}/csrf"))).GetProperty("token").GetString();
        Assert.NotEqual("forged.forged", fresh);
    }

    [Theory]
    [InlineData("/api/v1/auth/otp/request")]
    [InlineData("/api/v1/auth/otp/verify")]
    [InlineData("/api/v1/auth/logout")]
    public async Task State_changing_requests_without_a_valid_token_are_refused(string path)
    {
        await using var api = new AuthApi(db.ConnectionString);
        var good = api.NewBrowser();
        await good.FetchCsrfAsync();
        var otherToken = (await Browser.ReadAsync(await api.NewBrowser().GetAsync($"{Auth}/csrf"))).GetProperty("token").GetString();
        var body = new { phone = NewPhone(), requestId = Guid.NewGuid(), code = "123456" };

        // No token at all.
        await Problem(await api.NewBrowser().PostAsync(path, body, csrf: false), HttpStatusCode.Forbidden, "FORBIDDEN");

        // Header without the cookie.
        var noCookie = api.NewBrowser();
        noCookie.CsrfToken = good.CsrfToken;
        await Problem(await noCookie.PostAsync(path, body), HttpStatusCode.Forbidden, "FORBIDDEN");

        // Cookie without the header.
        var noHeader = api.NewBrowser();
        noHeader.Cookies["ss_csrf"] = good.CsrfToken!;
        await Problem(await noHeader.PostAsync(path, body, csrf: false), HttpStatusCode.Forbidden, "FORBIDDEN");

        // Header and cookie are both genuine tokens, but different ones.
        var mismatch = api.NewBrowser();
        mismatch.Cookies["ss_csrf"] = good.CsrfToken!;
        mismatch.CsrfToken = otherToken;
        await Problem(await mismatch.PostAsync(path, body), HttpStatusCode.Forbidden, "FORBIDDEN");

        // Header and cookie match, but nobody here issued the token.
        var forged = api.NewBrowser();
        forged.Cookies["ss_csrf"] = "aaaa.bbbb";
        forged.CsrfToken = "aaaa.bbbb";
        await Problem(await forged.PostAsync(path, body), HttpStatusCode.Forbidden, "FORBIDDEN");
    }

    [Fact]
    public async Task Safe_requests_never_need_a_token_and_a_good_token_lets_a_post_through()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();

        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/catalog/ping")).StatusCode);
        var withToken = await browser.PostAsync($"{Auth}/otp/request", new { phone = "nope" }); // reaches the endpoint, which says 400
        Assert.Equal(HttpStatusCode.BadRequest, withToken.StatusCode);
    }

    // ---------- OTP request ----------

    [Fact]
    public async Task Requesting_a_code_answers_202_and_texts_the_number()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var phone = NewPhone();

        var response = await api.NewBrowser().PostAsync($"{Auth}/otp/request", new { phone });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await Browser.ReadAsync(response);
        Assert.NotEqual(Guid.Empty, body.GetProperty("requestId").GetGuid());
        Assert.Equal(30, body.GetProperty("resendAfterSeconds").GetInt32());
        Assert.Equal(phone, Assert.Single(api.Sms.Sent).ToPhone);
        Assert.DoesNotContain(api.Sms.LastCode, await response.Content.ReadAsStringAsync()); // the code never comes back to the browser
    }

    [Theory]
    [InlineData("""{"phone":"12345"}""")]
    [InlineData("""{"phone":""}""")]
    [InlineData("""{}""")]
    [InlineData("""{"phone":"+449876543210"}""")]
    public async Task A_bad_phone_is_a_validation_problem_and_sends_nothing(string json)
    {
        await using var api = new AuthApi(db.ConnectionString);

        var response = await api.NewBrowser().PostAsync($"{Auth}/otp/request", json);

        var body = await Problem(response, HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        Assert.True(body.GetProperty("errors").TryGetProperty("phone", out _));
        Assert.Empty(api.Sms.Sent);
    }

    [Fact]
    public async Task Malformed_JSON_is_a_400_problem_not_a_crash()
    {
        await using var api = new AuthApi(db.ConnectionString);

        var response = await api.NewBrowser().PostAsync($"{Auth}/otp/request", "{ not json");

        await Problem(response, HttpStatusCode.BadRequest, "VALIDATION_FAILED");
    }

    [Fact]
    public async Task Asking_again_at_once_is_a_429_with_retry_after()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();
        var phone = NewPhone();
        await browser.PostAsync($"{Auth}/otp/request", new { phone });

        var again = await browser.PostAsync($"{Auth}/otp/request", new { phone });

        var body = await Problem(again, HttpStatusCode.TooManyRequests, "RATE_LIMITED");
        var seconds = body.GetProperty("retryAfterSeconds").GetInt32();
        Assert.InRange(seconds, 1, 30);
        Assert.Equal(seconds.ToString(), again.Headers.GetValues("Retry-After").Single());
        Assert.Single(api.Sms.Sent);
    }

    [Fact]
    public async Task When_the_SMS_provider_is_down_the_answer_is_503_with_a_stable_code()
    {
        await using var api = new AuthApi(db.ConnectionString);
        api.Sms.Fail = true;

        var response = await api.NewBrowser().PostAsync($"{Auth}/otp/request", new { phone = NewPhone() });

        await Problem(response, HttpStatusCode.ServiceUnavailable, "SMS_UNAVAILABLE");
    }

    // ---------- OTP verify and sign-in ----------

    [Fact]
    public async Task The_right_code_signs_in_creates_the_customer_and_sets_a_safe_cookie()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();
        var phone = NewPhone();
        var request = await browser.PostAsync($"{Auth}/otp/request", new { phone });
        var requestId = (await Browser.ReadAsync(request)).GetProperty("requestId").GetGuid();

        var response = await browser.PostAsync($"{Auth}/otp/verify", new { requestId, code = api.Sms.LastCode });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var customer = (await Browser.ReadAsync(response)).GetProperty("customer");
        Assert.Equal(phone, customer.GetProperty("phone").GetString());
        Assert.Equal(JsonValueKind.Null, customer.GetProperty("name").ValueKind);
        Assert.Equal(JsonValueKind.Null, customer.GetProperty("email").ValueKind);
        Assert.Empty(customer.GetProperty("savedSizes").EnumerateObject());

        var cookie = Browser.SetCookie(response, "ss_session")!;
        Assert.True(cookie.HttpOnly);
        Assert.Equal(SameSiteMode.Lax, cookie.SameSite);
        Assert.Equal("/", cookie.Path.Value);
        Assert.Equal(TimeSpan.FromDays(30), cookie.MaxAge);
        Assert.False(cookie.Secure); // Testing environment; see the Secure test below

        // The database holds only the hash of the cookie value.
        var stored = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT token_hash FROM identity.sessions s JOIN identity.customers c ON c.id = s.customer_id WHERE c.phone = @p",
            r => r.GetFieldValue<byte[]>(0), ("p", phone));
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(cookie.Value.Value!)), Assert.Single(stored));
        Assert.Equal(1, await Count("SELECT count(*) FROM identity.customers WHERE phone = @p AND last_login_at IS NOT NULL", ("p", phone)));

        // And the browser is now signed in.
        var me = await browser.GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(customer.GetProperty("id").GetGuid(), (await Browser.ReadAsync(me)).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task With_Secure_switched_on_both_cookies_carry_the_Secure_flag()
    {
        await using var api = new AuthApi(db.ConnectionString, settings: new() { ["Auth:CookieSecure"] = "true" });
        var browser = api.NewBrowser();

        var csrf = await browser.GetAsync($"{Auth}/csrf");
        Assert.True(Browser.SetCookie(csrf, "ss_csrf")!.Secure);

        var phone = NewPhone();
        var request = await browser.PostAsync($"{Auth}/otp/request", new { phone });
        var requestId = (await Browser.ReadAsync(request)).GetProperty("requestId").GetGuid();
        var verify = await browser.PostAsync($"{Auth}/otp/verify", new { requestId, code = api.Sms.LastCode });
        Assert.True(Browser.SetCookie(verify, "ss_session")!.Secure);
    }

    [Fact]
    public async Task Signing_in_again_finds_the_same_customer_and_starts_a_second_session()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var phone = NewPhone();
        var first = await api.NewBrowser().SignInAsync(phone);
        api.Clock.Advance(TimeSpan.FromSeconds(31));

        var second = await api.NewBrowser().SignInAsync(phone);

        Assert.Equal(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        Assert.Equal(1, await Count("SELECT count(*) FROM identity.customers WHERE phone = @p", ("p", phone)));
        Assert.Equal(2, await Count("SELECT count(*) FROM identity.sessions s JOIN identity.customers c ON c.id = s.customer_id WHERE c.phone = @p", ("p", phone)));
    }

    [Fact]
    public async Task A_wrong_code_counts_down_and_the_fifth_locks_the_phone()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();
        var request = await browser.PostAsync($"{Auth}/otp/request", new { phone = NewPhone() });
        var requestId = (await Browser.ReadAsync(request)).GetProperty("requestId").GetGuid();
        var wrong = api.Sms.LastCode == "000000" ? "111111" : "000000";

        for (var left = 4; left >= 1; left--)
        {
            var miss = await Problem(await browser.PostAsync($"{Auth}/otp/verify", new { requestId, code = wrong }), HttpStatusCode.BadRequest, "OTP_INVALID");
            Assert.Equal(left, miss.GetProperty("attemptsLeft").GetInt32());
        }

        var locked = await browser.PostAsync($"{Auth}/otp/verify", new { requestId, code = wrong });
        await Problem(locked, HttpStatusCode.TooManyRequests, "OTP_LOCKED");
        Assert.Equal("900", locked.Headers.GetValues("Retry-After").Single());

        // The right code is refused too, and no cookie was ever set.
        var right = await browser.PostAsync($"{Auth}/otp/verify", new { requestId, code = api.Sms.LastCode });
        await Problem(right, HttpStatusCode.TooManyRequests, "OTP_LOCKED");
        Assert.Null(Browser.SetCookie(right, "ss_session"));
    }

    [Fact]
    public async Task A_code_that_is_too_old_is_expired()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();
        var request = await browser.PostAsync($"{Auth}/otp/request", new { phone = NewPhone() });
        var requestId = (await Browser.ReadAsync(request)).GetProperty("requestId").GetGuid();
        api.Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));

        var response = await browser.PostAsync($"{Auth}/otp/verify", new { requestId, code = api.Sms.LastCode });

        await Problem(response, HttpStatusCode.BadRequest, "OTP_EXPIRED");
    }

    [Fact]
    public async Task A_code_works_only_once()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();
        var request = await browser.PostAsync($"{Auth}/otp/request", new { phone = NewPhone() });
        var requestId = (await Browser.ReadAsync(request)).GetProperty("requestId").GetGuid();
        var code = api.Sms.LastCode;
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync($"{Auth}/otp/verify", new { requestId, code })).StatusCode);

        var again = await api.NewBrowser().PostAsync($"{Auth}/otp/verify", new { requestId, code });

        await Problem(again, HttpStatusCode.BadRequest, "OTP_INVALID");
    }

    [Theory]
    [InlineData("""{"code":"123456"}""", "requestId")]
    [InlineData("""{"requestId":"00000000-0000-0000-0000-000000000000","code":"123456"}""", "requestId")]
    [InlineData("""{"requestId":"6f1d7c0a-8f3e-4b5a-9c11-1b2c3d4e5f60"}""", "code")]
    [InlineData("""{"requestId":"6f1d7c0a-8f3e-4b5a-9c11-1b2c3d4e5f60","code":"  "}""", "code")]
    [InlineData("""{}""", "requestId")]
    public async Task Missing_pieces_are_a_validation_problem(string json, string field)
    {
        await using var api = new AuthApi(db.ConnectionString);

        var response = await api.NewBrowser().PostAsync($"{Auth}/otp/verify", json);

        var body = await Problem(response, HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        Assert.True(body.GetProperty("errors").TryGetProperty(field, out _));
    }

    [Fact]
    public async Task A_request_id_that_does_not_exist_is_just_an_invalid_code()
    {
        await using var api = new AuthApi(db.ConnectionString);

        var response = await api.NewBrowser().PostAsync($"{Auth}/otp/verify", new { requestId = Guid.NewGuid(), code = "123456" });

        await Problem(response, HttpStatusCode.BadRequest, "OTP_INVALID");
    }

    // ---------- sessions ----------

    [Fact]
    public async Task Without_a_valid_session_me_is_a_401_problem()
    {
        await using var api = new AuthApi(db.ConnectionString);

        await Problem(await api.NewBrowser().GetAsync("/api/v1/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");

        var garbage = api.NewBrowser();
        garbage.Cookies["ss_session"] = "not-a-real-token";
        await Problem(await garbage.GetAsync("/api/v1/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");

        var huge = api.NewBrowser();
        huge.Cookies["ss_session"] = new string('a', 5000);
        await Problem(await huge.GetAsync("/api/v1/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Me_is_never_cached()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();
        await browser.SignInAsync(NewPhone());

        var response = await browser.GetAsync("/api/v1/me");

        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Two_customers_each_see_only_themselves()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var (phoneA, phoneB) = (NewPhone(), NewPhone());
        var a = api.NewBrowser();
        var b = api.NewBrowser();
        await a.SignInAsync(phoneA);
        api.Clock.Advance(TimeSpan.FromSeconds(31));
        await b.SignInAsync(phoneB);

        Assert.Equal(phoneA, (await Browser.ReadAsync(await a.GetAsync("/api/v1/me"))).GetProperty("phone").GetString());
        Assert.Equal(phoneB, (await Browser.ReadAsync(await b.GetAsync("/api/v1/me"))).GetProperty("phone").GetString());
    }

    [Fact]
    public async Task A_session_slides_forward_when_used_and_dies_after_30_idle_days()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();
        var phone = NewPhone();
        await browser.SignInAsync(phone);

        // Used 20 days later: still in, and the 30 days start again (cookie refreshed too).
        api.Clock.Advance(TimeSpan.FromDays(20));
        var used = await browser.GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.OK, used.StatusCode);
        Assert.Equal(TimeSpan.FromDays(30), Browser.SetCookie(used, "ss_session")!.MaxAge);
        var expires = await TestDb.ScalarAsync<DateTime>(db.ConnectionString,
            "SELECT max(s.expires_at) FROM identity.sessions s JOIN identity.customers c ON c.id = s.customer_id WHERE c.phone = @p", ("p", phone));
        Assert.InRange((new DateTimeOffset(expires, TimeSpan.Zero) - api.Clock.UtcNow).TotalDays, 29.99, 30.01);

        // 20 more days (40 since sign-in) is fine because of the slide; 31 idle days is not.
        api.Clock.Advance(TimeSpan.FromDays(20));
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/me")).StatusCode);
        api.Clock.Advance(TimeSpan.FromDays(31));
        await Problem(await browser.GetAsync("/api/v1/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Frequent_use_does_not_write_to_the_database_every_time()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();
        var phone = NewPhone();
        await browser.SignInAsync(phone);
        const string lastSeen = "SELECT s.last_seen_at FROM identity.sessions s JOIN identity.customers c ON c.id = s.customer_id WHERE c.phone = @p";
        var before = await TestDb.ScalarAsync<DateTime>(db.ConnectionString, lastSeen, ("p", phone));

        api.Clock.Advance(TimeSpan.FromMinutes(1));
        var response = await browser.GetAsync("/api/v1/me");

        Assert.Equal(before, await TestDb.ScalarAsync<DateTime>(db.ConnectionString, lastSeen, ("p", phone)));
        Assert.Null(Browser.SetCookie(response, "ss_session")); // no refresh either
    }

    [Fact]
    public async Task Logging_out_ends_the_session_everywhere_and_clears_the_cookie()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();
        var phone = NewPhone();
        await browser.SignInAsync(phone);
        var stolenCopy = api.NewBrowser();
        stolenCopy.Cookies["ss_session"] = browser.Cookies["ss_session"];

        var response = await browser.PostAsync($"{Auth}/logout");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.NotNull(Browser.SetCookie(response, "ss_session")); // sent back expired
        Assert.DoesNotContain("ss_session", browser.Cookies.Keys);
        Assert.Equal(1, await Count(
            "SELECT count(*) FROM identity.sessions s JOIN identity.customers c ON c.id = s.customer_id WHERE c.phone = @p AND s.revoked_at IS NOT NULL", ("p", phone)));
        await Problem(await stolenCopy.GetAsync("/api/v1/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED"); // the old cookie is dead
    }

    [Fact]
    public async Task Logging_out_when_not_signed_in_is_fine_and_a_logout_without_a_token_does_nothing()
    {
        await using var api = new AuthApi(db.ConnectionString);
        Assert.Equal(HttpStatusCode.NoContent, (await api.NewBrowser().PostAsync($"{Auth}/logout")).StatusCode);

        var browser = api.NewBrowser();
        await browser.SignInAsync(NewPhone());
        await Problem(await browser.PostAsync($"{Auth}/logout", csrf: false), HttpStatusCode.Forbidden, "FORBIDDEN"); // forged cross-site logout
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task Signing_in_replaces_the_session_the_browser_already_had()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var phone = NewPhone();
        var browser = api.NewBrowser();
        await browser.SignInAsync(phone);
        var oldCookie = browser.Cookies["ss_session"];
        api.Clock.Advance(TimeSpan.FromSeconds(31));

        await browser.SignInAsync(phone);

        Assert.NotEqual(oldCookie, browser.Cookies["ss_session"]);
        var replay = api.NewBrowser();
        replay.Cookies["ss_session"] = oldCookie;
        await Problem(await replay.GetAsync("/api/v1/me"), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/me")).StatusCode);
    }

    // ---------- profile ----------

    [Fact]
    public async Task The_profile_can_be_updated_cleared_and_partially_changed()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();
        await browser.SignInAsync(NewPhone());
        var email = $"asha{Guid.NewGuid():N}@example.com";

        var updated = await browser.PatchAsync("/api/v1/me",
            new { name = "  Asha Rao ", email = email.ToUpperInvariant(), savedSizes = new { shirt = "M", jeans = "32" } });

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var profile = await Browser.ReadAsync(updated);
        Assert.Equal("Asha Rao", profile.GetProperty("name").GetString());
        Assert.Equal(email, profile.GetProperty("email").GetString()); // stored lower case
        Assert.Equal("32", profile.GetProperty("savedSizes").GetProperty("jeans").GetString());

        // A field that is not sent stays; the profile read back matches.
        await browser.PatchAsync("/api/v1/me", new { name = "Asha R" });
        var read = await Browser.ReadAsync(await browser.GetAsync("/api/v1/me"));
        Assert.Equal("Asha R", read.GetProperty("name").GetString());
        Assert.Equal(email, read.GetProperty("email").GetString());
        Assert.Equal("M", read.GetProperty("savedSizes").GetProperty("shirt").GetString());

        // An empty object changes nothing; explicit nulls clear.
        Assert.Equal(HttpStatusCode.OK, (await browser.PatchAsync("/api/v1/me", "{}")).StatusCode);
        var cleared = await Browser.ReadAsync(await browser.PatchAsync("/api/v1/me", "{\"name\":null,\"email\":null,\"savedSizes\":null}"));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("name").ValueKind);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("email").ValueKind);
        Assert.Empty(cleared.GetProperty("savedSizes").EnumerateObject());
    }

    [Theory]
    [InlineData("""{"phone":"+919000000000"}""", "phone")]
    [InlineData("""{"email":"not-an-email"}""", "email")]
    [InlineData("""{"name":5}""", "name")]
    [InlineData("""{"savedSizes":{"Shirt":"M"}}""", "savedSizes")]
    [InlineData("""{"unknown":1}""", "unknown")]
    public async Task Bad_profile_changes_are_validation_problems_and_change_nothing(string json, string field)
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();
        var customer = await browser.SignInAsync(NewPhone());

        var response = await browser.PatchAsync("/api/v1/me", json);

        var body = await Problem(response, HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        Assert.True(body.GetProperty("errors").TryGetProperty(field, out _));
        Assert.Equal(customer.GetProperty("phone").GetString(), (await Browser.ReadAsync(await browser.GetAsync("/api/v1/me"))).GetProperty("phone").GetString());
    }

    [Fact]
    public async Task An_email_that_belongs_to_someone_else_is_refused_but_your_own_is_fine_to_resend()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var email = $"shared{Guid.NewGuid():N}@example.com";
        var first = api.NewBrowser();
        await first.SignInAsync(NewPhone());
        Assert.Equal(HttpStatusCode.OK, (await first.PatchAsync("/api/v1/me", new { email })).StatusCode);
        api.Clock.Advance(TimeSpan.FromSeconds(31));
        var second = api.NewBrowser();
        await second.SignInAsync(NewPhone());

        var clash = await second.PatchAsync("/api/v1/me", new { email });

        var body = await Problem(clash, HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        Assert.True(body.GetProperty("errors").TryGetProperty("email", out _));
        Assert.Equal(HttpStatusCode.OK, (await first.PatchAsync("/api/v1/me", new { email })).StatusCode);
    }

    [Fact]
    public async Task Profile_changes_need_a_session_and_a_token()
    {
        await using var api = new AuthApi(db.ConnectionString);

        await Problem(await api.NewBrowser().PatchAsync("/api/v1/me", new { name = "x" }), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");

        var browser = api.NewBrowser();
        await browser.SignInAsync(NewPhone());
        await Problem(await browser.PatchAsync("/api/v1/me", new { name = "x" }, csrf: false), HttpStatusCode.Forbidden, "FORBIDDEN");
    }

    // ---------- sign-in handlers (the cart merge seam) ----------

    private sealed class RecordingHandler : ICustomerSignInHandler
    {
        public List<(Guid CustomerId, string? GuestCartToken)> Calls { get; } = [];

        public Task OnSignedInAsync(Guid customerId, string? guestCartToken, CancellationToken cancellationToken = default)
        {
            lock (Calls)
            {
                Calls.Add((customerId, guestCartToken));
            }

            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingHandler : ICustomerSignInHandler
    {
        public Task OnSignedInAsync(Guid customerId, string? guestCartToken, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("cart is broken");
    }

    [Fact]
    public async Task Sign_in_hands_the_customer_and_the_guest_bag_token_to_the_handlers()
    {
        var recorder = new RecordingHandler();
        await using var api = new AuthApi(db.ConnectionString, services: s => s.AddSingleton<ICustomerSignInHandler>(recorder));
        var withBag = api.NewBrowser();
        withBag.Cookies["ss_cart"] = "guest-bag-token";

        var customer = await withBag.SignInAsync(NewPhone());
        api.Clock.Advance(TimeSpan.FromSeconds(31));
        await api.NewBrowser().SignInAsync(NewPhone());

        Assert.Equal(2, recorder.Calls.Count);
        Assert.Equal((customer.GetProperty("id").GetGuid(), "guest-bag-token"), recorder.Calls[0]);
        Assert.Null(recorder.Calls[1].GuestCartToken);
    }

    [Fact]
    public async Task A_failing_handler_never_blocks_the_sign_in()
    {
        await using var api = new AuthApi(db.ConnectionString, services: s => s.AddSingleton<ICustomerSignInHandler, ThrowingHandler>());
        var browser = api.NewBrowser();

        var customer = await browser.SignInAsync(NewPhone());

        Assert.NotEqual(Guid.Empty, customer.GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/me")).StatusCode);
    }
}
