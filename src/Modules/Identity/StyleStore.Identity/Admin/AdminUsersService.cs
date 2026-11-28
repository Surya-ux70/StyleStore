using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Identity.Admin;

/// <summary>An admin as the Admin users page shows them. Secrets never leave the service.</summary>
public sealed record AdminUserSummary(
    Guid Id, string Email, string Role, bool IsActive, bool TotpEnabled, bool InvitationPending, DateTimeOffset CreatedAt, DateTimeOffset? LastLoginAt)
{
    public static AdminUserSummary From(AdminUser a) => new(
        a.Id, a.Email, a.Role.ToString().ToLowerInvariant(), a.IsActive, a.TotpConfirmedAt is not null, a.PasswordHash is null, a.CreatedAt, a.LastLoginAt);
}

public enum AdminUserOutcome
{
    Ok,
    NotFound,

    /// <summary>The request was refused; <see cref="AdminUserResult.Field"/> and <see cref="AdminUserResult.Problem"/> say why.</summary>
    Refused,
}

public sealed record AdminUserResult(AdminUserOutcome Outcome, AdminUserSummary? User = null, string? Field = null, string? Problem = null, bool Created = false)
{
    public static AdminUserResult Refuse(string field, string problem) => new(AdminUserOutcome.Refused, Field: field, Problem: problem);
}

/// <summary>
/// The owner's Admin users page (build plan: invite by email, change role, disable, reset 2FA). Rules: the store always
/// keeps at least one active owner, nobody can change their own role or disable themselves, disabling or resetting
/// two-factor ends the admin's sessions at once, and every change is audited with before and after.
/// </summary>
public sealed class AdminUsersService(CommerceDbContext db, IClock clock, IAuditLog audit, AdminPasswordService passwords)
{
    public async Task<IReadOnlyList<AdminUserSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        (await db.Set<AdminUser>().AsNoTracking().OrderBy(a => a.Email).ToListAsync(cancellationToken)).Select(AdminUserSummary.From).ToList();

    /// <summary>Creates an admin without a password and emails them a link to choose one. Inviting a pending invitee again re-sends the link.</summary>
    public async Task<AdminUserResult> InviteAsync(Guid actorId, string? email, string? role, CancellationToken cancellationToken = default)
    {
        var normalised = (email ?? "").Trim().ToLowerInvariant();
        if (normalised.Length is 0 or > 254 || !MailAddress.TryCreate(normalised, out var parsed) || parsed.Address != normalised || !normalised.Contains('.', StringComparison.Ordinal))
        {
            return AdminUserResult.Refuse("email", "Enter a valid email address.");
        }

        if (!TryRole(role, out var adminRole))
        {
            return AdminUserResult.Refuse("role", "Role must be owner, merchandiser, fulfilment or support.");
        }

        var existing = await db.Set<AdminUser>().FirstOrDefaultAsync(a => a.Email == normalised, cancellationToken);
        if (existing is not null)
        {
            if (existing.PasswordHash is not null || !existing.IsActive)
            {
                return AdminUserResult.Refuse("email", "This email already belongs to an admin.");
            }

            var before = AdminUserSummary.From(existing);
            existing.Role = adminRole;
            await passwords.QueueInvitationAsync(existing, cancellationToken);
            audit.Record(AdminAuthService.Actor(actorId), "admin.invitation_resent", "admin_user", existing.Id.ToString(), before, AdminUserSummary.From(existing));
            await db.SaveChangesAsync(cancellationToken);
            return new AdminUserResult(AdminUserOutcome.Ok, AdminUserSummary.From(existing));
        }

        var admin = new AdminUser { Id = Guid.CreateVersion7(), Email = normalised, Role = adminRole, CreatedAt = clock.UtcNow };
        db.Add(admin);
        await passwords.QueueInvitationAsync(admin, cancellationToken);
        audit.Record(AdminAuthService.Actor(actorId), "admin.invited", "admin_user", admin.Id.ToString(), after: AdminUserSummary.From(admin));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return AdminUserResult.Refuse("email", "This email already belongs to an admin.");
        }

        return new AdminUserResult(AdminUserOutcome.Ok, AdminUserSummary.From(admin), Created: true);
    }

    /// <summary>Changes role and/or active state. Null means "leave as it is".</summary>
    public async Task<AdminUserResult> UpdateAsync(Guid actorId, Guid id, string? role, bool? isActive, CancellationToken cancellationToken = default)
    {
        AdminRole? newRole = null;
        if (role is not null)
        {
            if (!TryRole(role, out var parsed))
            {
                return AdminUserResult.Refuse("role", "Role must be owner, merchandiser, fulfilment or support.");
            }

            newRole = parsed;
        }

        // One role/active change at a time (advisory lock), so two owners demoting each other at once cannot both succeed
        // and leave the store without an owner.
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('identity.admin_users.roles'))", cancellationToken);
        var admin = await db.Set<AdminUser>().FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (admin is null)
        {
            return new AdminUserResult(AdminUserOutcome.NotFound);
        }

        var demotes = newRole is { } r && r != admin.Role;
        var disables = isActive == false && admin.IsActive;
        if (id == actorId && (demotes || disables))
        {
            return AdminUserResult.Refuse(demotes ? "role" : "isActive", "You cannot change your own role or disable your own account. Ask another owner.");
        }

        // The last active owner stays an active owner, so the store can never lock itself out of admin users and settings.
        var losesOwner = admin.Role == AdminRole.Owner && admin.IsActive && ((demotes && newRole != AdminRole.Owner) || disables);
        if (losesOwner && await db.Set<AdminUser>().CountAsync(a => a.Role == AdminRole.Owner && a.IsActive, cancellationToken) <= 1)
        {
            return AdminUserResult.Refuse(demotes ? "role" : "isActive", "The store needs at least one active owner.");
        }

        var before = AdminUserSummary.From(admin);
        admin.Role = newRole ?? admin.Role;
        admin.IsActive = isActive ?? admin.IsActive;
        if (disables)
        {
            await AdminAuthService.RevokeAllSessionsAsync(db, admin.Id, clock.UtcNow, cancellationToken);
        }

        var after = AdminUserSummary.From(admin);
        // Recorded even when nothing changed: every admin write is audited (CLAUDE.md), and "tried, no change" is useful too.
        audit.Record(AdminAuthService.Actor(actorId), "admin.updated", "admin_user", admin.Id.ToString(), before, after);

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new AdminUserResult(AdminUserOutcome.Ok, after);
    }

    /// <summary>For a lost phone: switches two-factor off, deletes the recovery codes and ends every session. Setup is forced at the next sign-in.</summary>
    public async Task<AdminUserResult> ResetTwoFactorAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default)
    {
        var admin = await db.Set<AdminUser>().FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (admin is null)
        {
            return new AdminUserResult(AdminUserOutcome.NotFound);
        }

        var before = AdminUserSummary.From(admin);
        admin.TotpSecret = null;
        admin.TotpConfirmedAt = null;
        admin.TotpLastStep = null;
        await db.Set<AdminRecoveryCode>().Where(c => c.AdminUserId == id).ExecuteDeleteAsync(cancellationToken);
        await AdminAuthService.RevokeAllSessionsAsync(db, id, clock.UtcNow, cancellationToken);
        audit.Record(AdminAuthService.Actor(actorId), "admin.two_factor_reset", "admin_user", id.ToString(), before, AdminUserSummary.From(admin));
        await db.SaveChangesAsync(cancellationToken);
        return new AdminUserResult(AdminUserOutcome.Ok, AdminUserSummary.From(admin));
    }

    private static bool TryRole(string? text, out AdminRole role) =>
        Enum.TryParse(text?.Trim(), ignoreCase: true, out role) && Enum.IsDefined(role) && !int.TryParse(text, out _);
}
