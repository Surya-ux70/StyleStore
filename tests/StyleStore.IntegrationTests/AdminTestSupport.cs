using System.Net;
using System.Text.Json;
using StyleStore.Identity.Admin;
using StyleStore.Identity.Domain;
using StyleStore.Migrations;

namespace StyleStore.IntegrationTests;

/// <summary>An admin made directly in the database for a test, with the password and (optionally) the authenticator secret.</summary>
public sealed record TestAdmin(Guid Id, string Email, string Password, AdminRole Role, byte[]? TotpSecret)
{
    /// <summary>The code an authenticator app would show right now.</summary>
    public string CodeAt(DateTimeOffset now) => Totp.Code(TotpSecret!, Totp.StepAt(now));
}

public static class AdminTestSupport
{
    /// <summary>Same value as ApiFactory's Auth:TotpEncryptionKey.</summary>
    public static readonly byte[] TotpKey = Convert.FromBase64String("dGVzdC1vbmx5LXRvdHAta2V5LTAxMjM0NTY3ODlhYmM=");

    public const string Password = "correct horse battery staple";

    public static async Task<TestAdmin> CreateAdminAsync(
        string connectionString, AdminRole role = AdminRole.Owner, bool withTotp = true, bool active = true, bool withPassword = true)
    {
        var admin = new AdminUser
        {
            Id = Guid.CreateVersion7(),
            Email = $"admin{Guid.NewGuid():N}@example.com",
            Role = role,
            IsActive = active,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        if (withPassword)
        {
            admin.PasswordHash = AdminPasswords.Hash(admin, Password);
        }

        byte[]? secret = null;
        if (withTotp)
        {
            secret = Totp.NewSecret();
            admin.TotpSecret = new SecretBox(TotpKey).Encrypt(secret, AdminAuthService.Owner(admin.Id));
            admin.TotpConfirmedAt = DateTimeOffset.UtcNow;
        }

        await using var context = CommerceDbContextFactory.Create(connectionString);
        context.Add(admin);
        await context.SaveChangesAsync();
        return new TestAdmin(admin.Id, admin.Email, Password, role, secret);
    }

    public static async Task<string> LoginAsync(this Browser browser, TestAdmin admin, string? password = null)
    {
        var response = await browser.PostAsync("/api/v1/admin/auth/login", new { email = admin.Email, password = password ?? admin.Password });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"login answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await Browser.ReadAsync(response)).GetProperty("challengeId").GetString()!;
    }

    /// <summary>Password and current authenticator code: a signed-in admin browser. Moves the clock one step on, so codes are never reused.</summary>
    public static async Task<JsonElement> SignInAdminAsync(this Browser browser, TestAdmin admin, FakeClock clock)
    {
        clock.Advance(TimeSpan.FromSeconds(Totp.StepSeconds));
        var challengeId = await browser.LoginAsync(admin);
        var response = await browser.PostAsync("/api/v1/admin/auth/totp/verify", new { challengeId, code = admin.CodeAt(clock.UtcNow) });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"verify answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await Browser.ReadAsync(response)).GetProperty("admin");
    }

    /// <summary>The emails queued for an address (SendEmail outbox rows that are still pending).</summary>
    public static Task<List<string>> QueuedEmailsAsync(string connectionString, string to) => TestDb.QueryAsync(connectionString,
        "SELECT payload::text FROM platform.outbox_messages WHERE type = 'SendEmail' AND payload ->> 'to' = @to ORDER BY occurred_at",
        r => r.GetString(0), ("to", to));
}
