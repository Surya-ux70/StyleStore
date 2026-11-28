using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StyleStore.Identity.Auth;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;
using StyleStore.SharedKernel.Email;

namespace StyleStore.Identity.Admin;

/// <summary>What an admin and the admin UI see about the signed-in admin (GET /admin/auth/me).</summary>
public sealed record AdminMe(Guid Id, string Email, string Role, IReadOnlyList<string> Permissions)
{
    public static AdminMe From(AdminUser admin) =>
        new(admin.Id, admin.Email, admin.Role.ToString().ToLowerInvariant(), [.. AdminPermissions.For(admin.Role).Order()]);
}

public enum AdminLoginStatus
{
    /// <summary>Password accepted; prove the second factor (or set one up) with the challenge token.</summary>
    Challenge,
    InvalidCredentials,
    Locked,
}

public sealed record AdminLoginResult(AdminLoginStatus Status, string? ChallengeToken = null, bool NeedsTotpSetup = false, int RetryAfterSeconds = 0);

public enum TotpSetupStatus
{
    Ready,
    ChallengeInvalid,
    AlreadySetUp,
}

public sealed record TotpSetupResult(TotpSetupStatus Status, string? OtpAuthUri = null, string? Secret = null, IReadOnlyList<string>? RecoveryCodes = null);

public enum AdminSignInStatus
{
    SignedIn,

    /// <summary>Unknown, expired, used up or already completed: start again at the password.</summary>
    ChallengeInvalid,
    InvalidCode,
    Locked,

    /// <summary>Verify was called but the admin has no authenticator yet (call setup), or confirm was called before setup.</summary>
    SetupRequired,
    AlreadySetUp,
}

public sealed record AdminSignInResult(
    AdminSignInStatus Status,
    AdminMe? Admin = null,
    string? SessionToken = null,
    string? DeviceToken = null,
    int AttemptsLeft = 0,
    int RetryAfterSeconds = 0,
    int? RecoveryCodesLeft = null);

/// <summary>
/// Admin sign-in (M2 plan): email and password, then a code from an authenticator app. Setting up the authenticator is
/// forced on the first sign-in and gives ten single-use recovery codes. Five wrong passwords or codes lock the account for
/// 15 minutes. A session lasts 8 hours, or 30 minutes without use. A sign-in from a new browser is emailed to the admin.
/// Every outcome that changes something is written to the audit log.
/// </summary>
public sealed class AdminAuthService(
    CommerceDbContext db, IClock clock, IOptions<AuthOptions> options, IOutbox outbox, IAuditLog audit, ILogger<AdminAuthService> logger)
{
    private const int MaxUserAgentLength = 300;

    private SecretBox Box => new(options.Value.TotpKeyBytes() ?? throw new InvalidOperationException("Auth:TotpEncryptionKey is not a 32-byte base64 key."));

    public async Task<AdminLoginResult> LoginAsync(string? email, string? password, IPAddress? ip, CancellationToken cancellationToken = default)
    {
        var normalised = (email ?? "").Trim().ToLowerInvariant();
        var admin = normalised.Length is > 0 and <= 254
            ? await db.Set<AdminUser>().FirstOrDefaultAsync(a => a.Email == normalised, cancellationToken)
            : null;
        var usable = admin is { IsActive: true } ? admin : null;
        var now = clock.UtcNow;

        // The password is always checked (against a dummy hash when there is no usable account), so the response time does
        // not reveal whether an email belongs to an admin, is disabled, or is locked.
        var correct = AdminPasswords.Verify(usable, password, out var rehash);

        if (usable?.LockedUntil > now)
        {
            return new AdminLoginResult(AdminLoginStatus.Locked, RetryAfterSeconds: Seconds(usable.LockedUntil.Value - now));
        }

        if (!correct || usable is null)
        {
            if (usable?.PasswordHash is not null && await RegisterFailureAsync(usable.Id, cancellationToken) is { Locked: true })
            {
                return new AdminLoginResult(AdminLoginStatus.Locked, RetryAfterSeconds: Seconds(AuthConstants.AdminLockFor));
            }

            return new AdminLoginResult(AdminLoginStatus.InvalidCredentials);
        }

        if (rehash)
        {
            usable.PasswordHash = AdminPasswords.Hash(usable, password!);
        }

        var token = SecureTokens.New();
        db.Add(new AdminLoginChallenge
        {
            Id = Guid.CreateVersion7(),
            AdminUserId = usable.Id,
            TokenHash = SecureTokens.Hash(token),
            CreatedAt = now,
            ExpiresAt = now + AuthConstants.AdminChallengeLifetime,
            Ip = ip,
        });
        await db.SaveChangesAsync(cancellationToken);
        return new AdminLoginResult(AdminLoginStatus.Challenge, token, NeedsTotpSetup: usable.TotpConfirmedAt is null);
    }

    /// <summary>Creates a new authenticator secret and ten recovery codes. Can be repeated until confirmed; each call replaces the last.</summary>
    public async Task<TotpSetupResult> SetupAsync(string? challengeToken, CancellationToken cancellationToken = default)
    {
        var found = await LoadChallengeAsync(challengeToken, cancellationToken);
        if (found is null)
        {
            return new TotpSetupResult(TotpSetupStatus.ChallengeInvalid);
        }

        var (challenge, admin) = found.Value;
        if (admin.TotpConfirmedAt is not null)
        {
            return new TotpSetupResult(TotpSetupStatus.AlreadySetUp);
        }

        var secret = Totp.NewSecret();
        challenge.PendingTotpSecret = Box.Encrypt(secret, Owner(admin.Id));

        // Recovery codes only work once an authenticator is confirmed, so they can be stored now.
        await db.Set<AdminRecoveryCode>().Where(c => c.AdminUserId == admin.Id).ExecuteDeleteAsync(cancellationToken);
        var codes = RecoveryCodes.New();
        db.AddRange(codes.Select(code => new AdminRecoveryCode { Id = Guid.CreateVersion7(), AdminUserId = admin.Id, CodeHash = RecoveryCodes.Hash(code) }));
        await db.SaveChangesAsync(cancellationToken);

        return new TotpSetupResult(TotpSetupStatus.Ready, Totp.Uri(admin.Email, secret), Base32.Encode(secret), codes);
    }

    /// <summary>The first code from the new authenticator: proves the setup worked, switches two-factor on, and signs in.</summary>
    public async Task<AdminSignInResult> ConfirmSetupAsync(
        string? challengeToken, string? code, IPAddress? ip, string? userAgent, string? deviceToken, CancellationToken cancellationToken = default)
    {
        var found = await LoadChallengeAsync(challengeToken, cancellationToken);
        if (found is null)
        {
            return new AdminSignInResult(AdminSignInStatus.ChallengeInvalid);
        }

        var (challenge, admin) = found.Value;
        if (admin.TotpConfirmedAt is not null)
        {
            return new AdminSignInResult(AdminSignInStatus.AlreadySetUp);
        }

        if (challenge.PendingTotpSecret is null)
        {
            return new AdminSignInResult(AdminSignInStatus.SetupRequired);
        }

        if (!await TakeAttemptAsync(challenge.Id, cancellationToken))
        {
            return new AdminSignInResult(AdminSignInStatus.ChallengeInvalid);
        }

        var now = clock.UtcNow;
        var step = Totp.Match(Box.Decrypt(challenge.PendingTotpSecret, Owner(admin.Id)), code?.Trim(), now, null);
        if (step is null)
        {
            return await FailAsync(admin.Id, cancellationToken);
        }

        admin.TotpSecret = challenge.PendingTotpSecret;
        admin.TotpConfirmedAt = now;
        admin.TotpLastStep = step;
        audit.Record(Actor(admin.Id), "admin.totp_enabled", "admin_user", admin.Id.ToString());
        return await CompleteAsync(challenge, admin, ip, userAgent, deviceToken, null, cancellationToken);
    }

    /// <summary>The second step for an admin with an authenticator: a 6-digit code, or one of the recovery codes.</summary>
    public async Task<AdminSignInResult> VerifyAsync(
        string? challengeToken, string? code, IPAddress? ip, string? userAgent, string? deviceToken, CancellationToken cancellationToken = default)
    {
        var found = await LoadChallengeAsync(challengeToken, cancellationToken);
        if (found is null)
        {
            return new AdminSignInResult(AdminSignInStatus.ChallengeInvalid);
        }

        var (challenge, admin) = found.Value;
        if (admin.TotpConfirmedAt is null || admin.TotpSecret is null)
        {
            return new AdminSignInResult(AdminSignInStatus.SetupRequired);
        }

        if (!await TakeAttemptAsync(challenge.Id, cancellationToken))
        {
            return new AdminSignInResult(AdminSignInStatus.ChallengeInvalid);
        }

        var now = clock.UtcNow;
        var typed = (code ?? "").Trim();
        int? recoveryLeft = null;

        if (typed.Length == Totp.Digits && typed.All(char.IsAsciiDigit))
        {
            var step = Totp.Match(Box.Decrypt(admin.TotpSecret, Owner(admin.Id)), typed, now, admin.TotpLastStep);
            // Record the step atomically: the same code sent twice at once signs in only once.
            var accepted = step is not null && await db.Set<AdminUser>()
                .Where(a => a.Id == admin.Id && (a.TotpLastStep == null || a.TotpLastStep < step))
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.TotpLastStep, step), cancellationToken) == 1;
            if (!accepted)
            {
                return await FailAsync(admin.Id, cancellationToken);
            }

            admin.TotpLastStep = step;
        }
        else
        {
            var hash = RecoveryCodes.Hash(typed);
            var used = typed.Length is > 0 and <= 20 && await db.Set<AdminRecoveryCode>()
                .Where(c => c.AdminUserId == admin.Id && c.CodeHash == hash && c.UsedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAt, now), cancellationToken) == 1;
            if (!used)
            {
                return await FailAsync(admin.Id, cancellationToken);
            }

            recoveryLeft = await db.Set<AdminRecoveryCode>().CountAsync(c => c.AdminUserId == admin.Id && c.UsedAt == null, cancellationToken);
            audit.Record(Actor(admin.Id), "admin.recovery_code_used", "admin_user", admin.Id.ToString(), after: new { left = recoveryLeft });
        }

        return await CompleteAsync(challenge, admin, ip, userAgent, deviceToken, recoveryLeft, cancellationToken);
    }

    public async Task LogoutAsync(string sessionToken, CancellationToken cancellationToken = default)
    {
        var hash = SecureTokens.Hash(sessionToken);
        var now = clock.UtcNow;
        await db.Set<AdminSession>()
            .Where(s => s.TokenHash == hash && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), cancellationToken);
    }

    public async Task<AdminMe?> GetMeAsync(Guid adminId, CancellationToken cancellationToken = default) =>
        await db.Set<AdminUser>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == adminId && a.IsActive, cancellationToken) is { } admin
            ? AdminMe.From(admin)
            : null;

    /// <summary>Ends every session of an admin (password change, disable, two-factor reset).</summary>
    public static Task RevokeAllSessionsAsync(CommerceDbContext db, Guid adminId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.Set<AdminSession>()
            .Where(s => s.AdminUserId == adminId && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), cancellationToken);

    private async Task<AdminSignInResult> CompleteAsync(
        AdminLoginChallenge challenge, AdminUser admin, IPAddress? ip, string? userAgent, string? deviceToken, int? recoveryLeft,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var completed = await db.Set<AdminLoginChallenge>()
            .Where(c => c.Id == challenge.Id && c.CompletedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CompletedAt, now), cancellationToken);
        if (completed != 1)
        {
            return new AdminSignInResult(AdminSignInStatus.ChallengeInvalid); // a parallel request finished it first
        }

        admin.FailedAttempts = 0;
        admin.LockedUntil = null;
        admin.LastLoginAt = now;

        var sessionToken = SecureTokens.New();
        var agent = userAgent is { Length: > MaxUserAgentLength } ? userAgent[..MaxUserAgentLength] : userAgent;
        db.Add(new AdminSession
        {
            Id = Guid.CreateVersion7(),
            AdminUserId = admin.Id,
            TokenHash = SecureTokens.Hash(sessionToken),
            CreatedAt = now,
            LastSeenAt = now,
            ExpiresAt = now + AuthConstants.AdminSessionLifetime,
            Ip = ip,
            UserAgent = agent,
        });

        // New browser? Remember it, and email the admin unless this is the very first browser they ever used.
        var newDevice = false;
        AdminDevice? known = null;
        if (SecureTokens.LooksValid(deviceToken))
        {
            var deviceHash = SecureTokens.Hash(deviceToken!);
            known = await db.Set<AdminDevice>().FirstOrDefaultAsync(d => d.AdminUserId == admin.Id && d.DeviceHash == deviceHash, cancellationToken);
        }

        if (known is not null)
        {
            known.LastSeenAt = now;
            known.UserAgent = agent;
        }
        else
        {
            var hadDevices = await db.Set<AdminDevice>().AnyAsync(d => d.AdminUserId == admin.Id, cancellationToken);
            deviceToken = SecureTokens.LooksValid(deviceToken) ? deviceToken : SecureTokens.New();
            db.Add(new AdminDevice
            {
                Id = Guid.CreateVersion7(),
                AdminUserId = admin.Id,
                DeviceHash = SecureTokens.Hash(deviceToken!),
                FirstSeenAt = now,
                LastSeenAt = now,
                UserAgent = agent,
            });
            newDevice = true;
            if (hadDevices)
            {
                outbox.Enqueue(EmailOutbox.EventType, AdminEmails.NewDevice(admin.Email, now, agent, ip?.ToString()));
            }
        }

        audit.Record(Actor(admin.Id), "admin.signed_in", "admin_user", admin.Id.ToString(), after: new { ip = ip?.ToString(), newDevice });
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Admin {AdminId} signed in (new device: {NewDevice})", admin.Id, newDevice);
        return new AdminSignInResult(AdminSignInStatus.SignedIn, AdminMe.From(admin), sessionToken, deviceToken, RecoveryCodesLeft: recoveryLeft);
    }

    /// <summary>An open challenge (not completed, not expired, guesses left) of an active admin, tracked for changes.</summary>
    private async Task<(AdminLoginChallenge Challenge, AdminUser Admin)?> LoadChallengeAsync(string? token, CancellationToken cancellationToken)
    {
        if (!SecureTokens.LooksValid(token))
        {
            return null;
        }

        var hash = SecureTokens.Hash(token!);
        var now = clock.UtcNow;
        var challenge = await db.Set<AdminLoginChallenge>().FirstOrDefaultAsync(
            c => c.TokenHash == hash && c.CompletedAt == null && c.ExpiresAt > now && c.Attempts < AuthConstants.AdminMaxFailedAttempts,
            cancellationToken);
        if (challenge is null)
        {
            return null;
        }

        var admin = await db.Set<AdminUser>().FirstOrDefaultAsync(a => a.Id == challenge.AdminUserId && a.IsActive, cancellationToken);
        return admin is null || admin.LockedUntil > now ? null : (challenge, admin);
    }

    /// <summary>One guess on a challenge, taken atomically so parallel guesses cannot exceed the limit.</summary>
    private async Task<bool> TakeAttemptAsync(Guid challengeId, CancellationToken cancellationToken) =>
        await db.Set<AdminLoginChallenge>()
            .Where(c => c.Id == challengeId && c.CompletedAt == null && c.Attempts < AuthConstants.AdminMaxFailedAttempts)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Attempts, c => c.Attempts + 1), cancellationToken) == 1;

    private async Task<AdminSignInResult> FailAsync(Guid adminId, CancellationToken cancellationToken)
    {
        var (locked, failed) = await RegisterFailureAsync(adminId, cancellationToken);
        return locked
            ? new AdminSignInResult(AdminSignInStatus.Locked, RetryAfterSeconds: Seconds(AuthConstants.AdminLockFor))
            : new AdminSignInResult(AdminSignInStatus.InvalidCode, AttemptsLeft: Math.Max(0, AuthConstants.AdminMaxFailedAttempts - failed));
    }

    /// <summary>Counts a wrong password or code; the fifth locks the account for 15 minutes and voids its open challenges.</summary>
    private async Task<(bool Locked, int Failed)> RegisterFailureAsync(Guid adminId, CancellationToken cancellationToken)
    {
        await db.Set<AdminUser>().Where(a => a.Id == adminId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.FailedAttempts, a => a.FailedAttempts + 1), cancellationToken);
        var failed = await db.Set<AdminUser>().Where(a => a.Id == adminId).Select(a => a.FailedAttempts).SingleAsync(cancellationToken);
        if (failed < AuthConstants.AdminMaxFailedAttempts)
        {
            return (false, failed);
        }

        var now = clock.UtcNow;
        var until = now + AuthConstants.AdminLockFor;
        await db.Set<AdminUser>().Where(a => a.Id == adminId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LockedUntil, until).SetProperty(a => a.FailedAttempts, 0), cancellationToken);
        await db.Set<AdminLoginChallenge>().Where(c => c.AdminUserId == adminId && c.CompletedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CompletedAt, now), cancellationToken);

        db.ChangeTracker.Clear(); // the tracked admin is stale now; nothing else is saved after a lock
        audit.Record("system", "admin.locked", "admin_user", adminId.ToString(), after: new { until });
        await db.SaveChangesAsync(cancellationToken);
        logger.LogWarning("Admin {AdminId} locked for {Minutes} minutes after {Attempts} failed attempts", adminId, AuthConstants.AdminLockFor.TotalMinutes, failed);
        return (true, failed);
    }

    /// <summary>Associated data for the encrypted TOTP secret: ties it to its admin row.</summary>
    public static string Owner(Guid adminId) => $"totp:{adminId:N}";

    public static string Actor(Guid adminId) => $"admin:{adminId}";

    private static int Seconds(TimeSpan span) => Math.Max(1, (int)Math.Ceiling(span.TotalSeconds));
}
