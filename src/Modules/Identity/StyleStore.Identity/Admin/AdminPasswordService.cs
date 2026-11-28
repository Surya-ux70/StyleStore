using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;
using StyleStore.SharedKernel.Email;

namespace StyleStore.Identity.Admin;

public enum PasswordResetStatus
{
    Done,
    InvalidToken,
    WeakPassword,
}

public sealed record PasswordResetResult(PasswordResetStatus Status, string? Problem = null);

/// <summary>
/// One-time links for setting an admin password: "forgot password" (30 minutes) and invitations from an owner (72 hours).
/// The link carries a random token; only its hash is stored. Using a link ends every session of that admin.
/// </summary>
public sealed class AdminPasswordService(
    CommerceDbContext db, IClock clock, IOutbox outbox, IAuditLog audit, IConfiguration configuration, ILogger<AdminPasswordService> logger)
{
    public static readonly TimeSpan ResetLifetime = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan InviteLifetime = TimeSpan.FromHours(72);

    /// <summary>A new reset link is not sent if one went out less than this long ago (stops the form being used to spam an inbox).</summary>
    public static readonly TimeSpan ResendGap = TimeSpan.FromMinutes(2);

    private string BaseUrl => (configuration["App:StoreBaseUrl"] ?? "http://localhost:3000").TrimEnd('/');

    /// <summary>
    /// Sends a reset link if the email belongs to an active admin who has a password. Says nothing either way, so the form
    /// cannot be used to find out which emails are admins.
    /// </summary>
    public async Task ForgotAsync(string? email, CancellationToken cancellationToken = default)
    {
        var normalised = (email ?? "").Trim().ToLowerInvariant();
        if (normalised.Length is 0 or > 254)
        {
            return;
        }

        var admin = await db.Set<AdminUser>().AsNoTracking()
            .FirstOrDefaultAsync(a => a.Email == normalised && a.IsActive && a.PasswordHash != null, cancellationToken);
        if (admin is null)
        {
            return;
        }

        var now = clock.UtcNow;
        var recent = now - ResendGap;
        if (await db.Set<AdminPasswordToken>().AnyAsync(
                t => t.AdminUserId == admin.Id && t.Purpose == AdminPasswordTokenPurpose.Reset && t.UsedAt == null && t.CreatedAt > recent,
                cancellationToken))
        {
            return;
        }

        var token = await IssueAsync(admin.Id, AdminPasswordTokenPurpose.Reset, now, cancellationToken);
        outbox.Enqueue(EmailOutbox.EventType, AdminEmails.PasswordReset(admin.Email, $"{BaseUrl}/admin/reset-password?token={token}", ResetLifetime));
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Password reset link queued for admin {AdminId}", admin.Id);
    }

    /// <summary>Creates an invitation link for an admin who has no password yet, and queues the email. The caller saves.</summary>
    public async Task QueueInvitationAsync(AdminUser admin, CancellationToken cancellationToken = default)
    {
        var token = await IssueAsync(admin.Id, AdminPasswordTokenPurpose.Invite, clock.UtcNow, cancellationToken);
        outbox.Enqueue(
            EmailOutbox.EventType,
            AdminEmails.Invitation(admin.Email, admin.Role.ToString().ToLowerInvariant(), $"{BaseUrl}/admin/accept-invite?token={token}", InviteLifetime));
    }

    /// <summary>Sets the password from a reset or invitation link.</summary>
    public async Task<PasswordResetResult> ResetAsync(string? token, string? password, CancellationToken cancellationToken = default)
    {
        if (!SecureTokens.LooksValid(token))
        {
            return new PasswordResetResult(PasswordResetStatus.InvalidToken);
        }

        var now = clock.UtcNow;
        var hash = SecureTokens.Hash(token!);
        var link = await db.Set<AdminPasswordToken>()
            .FirstOrDefaultAsync(t => t.TokenHash == hash && t.UsedAt == null && t.ExpiresAt > now, cancellationToken);
        var admin = link is null ? null : await db.Set<AdminUser>().FirstOrDefaultAsync(a => a.Id == link.AdminUserId && a.IsActive, cancellationToken);
        if (link is null || admin is null)
        {
            return new PasswordResetResult(PasswordResetStatus.InvalidToken);
        }

        if (AdminPasswords.Problem(password, admin.Email) is { } problem)
        {
            return new PasswordResetResult(PasswordResetStatus.WeakPassword, problem);
        }

        // Use the link atomically: two clicks at once set the password once.
        var used = await db.Set<AdminPasswordToken>()
            .Where(t => t.Id == link.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);
        if (used != 1)
        {
            return new PasswordResetResult(PasswordResetStatus.InvalidToken);
        }

        // Every other open link for this admin stops working too, and so does every session.
        await db.Set<AdminPasswordToken>()
            .Where(t => t.AdminUserId == admin.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);
        await AdminAuthService.RevokeAllSessionsAsync(db, admin.Id, now, cancellationToken);

        admin.PasswordHash = AdminPasswords.Hash(admin, password!);
        admin.PasswordChangedAt = now;
        admin.FailedAttempts = 0;
        admin.LockedUntil = null;
        audit.Record(
            AdminAuthService.Actor(admin.Id),
            link.Purpose == AdminPasswordTokenPurpose.Invite ? "admin.invitation_accepted" : "admin.password_reset",
            "admin_user",
            admin.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        return new PasswordResetResult(PasswordResetStatus.Done);
    }

    /// <summary>A new link; older open links of the same kind stop working.</summary>
    private async Task<string> IssueAsync(Guid adminId, AdminPasswordTokenPurpose purpose, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await db.Set<AdminPasswordToken>()
            .Where(t => t.AdminUserId == adminId && t.Purpose == purpose && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);

        var token = SecureTokens.New();
        db.Add(new AdminPasswordToken
        {
            Id = Guid.CreateVersion7(),
            AdminUserId = adminId,
            TokenHash = SecureTokens.Hash(token),
            Purpose = purpose,
            CreatedAt = now,
            ExpiresAt = now + (purpose == AdminPasswordTokenPurpose.Invite ? InviteLifetime : ResetLifetime),
        });
        return token;
    }
}
