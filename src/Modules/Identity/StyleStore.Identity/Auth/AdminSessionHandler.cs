using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StyleStore.Identity.Admin;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;
using StyleStore.Web;

namespace StyleStore.Identity.Auth;

/// <summary>
/// Signs a request in from the ss_admin cookie. The session must be unrevoked, within 8 hours of sign-in, used in the last
/// 30 minutes, and belong to an active admin with two-factor sign-in on. The role is read from the database on every
/// request, so a role change or a disabled account takes effect at once.
/// </summary>
public sealed class AdminSessionHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, CommerceDbContext db, IClock clock)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SessionIdClaim = "admin_sid";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = Request.Cookies[AuthConstants.AdminCookie];
        if (!SecureTokens.LooksValid(token))
        {
            return AuthenticateResult.NoResult();
        }

        var hash = SecureTokens.Hash(token!);
        var now = clock.UtcNow;
        var idleSince = now - AuthConstants.AdminIdleTimeout;
        var found = await (
                from s in db.Set<AdminSession>().AsNoTracking()
                join a in db.Set<AdminUser>().AsNoTracking() on s.AdminUserId equals a.Id
                where s.TokenHash == hash && s.RevokedAt == null && s.ExpiresAt > now && s.LastSeenAt > idleSince
                      && a.IsActive && a.TotpConfirmedAt != null
                select new { SessionId = s.Id, AdminId = a.Id, a.Role, s.LastSeenAt })
            .FirstOrDefaultAsync(Context.RequestAborted);
        if (found is null)
        {
            return AuthenticateResult.NoResult();
        }

        if (now - found.LastSeenAt > AuthConstants.AdminTouchAfter)
        {
            await db.Set<AdminSession>().Where(s => s.Id == found.SessionId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSeenAt, now), Context.RequestAborted);
        }

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, found.AdminId.ToString()),
                new Claim(ClaimTypes.Role, found.Role.ToString()),
                new Claim(SessionIdClaim, found.SessionId.ToString()),
            ],
            Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties) =>
        await ApiProblems.Unauthenticated("Admin sign-in required").ExecuteAsync(Context);

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        await ApiProblems.Forbidden().ExecuteAsync(Context);

    /// <summary>The role of the signed-in admin, from the claims this handler issued.</summary>
    public static AdminRole? RoleOf(ClaimsPrincipal user) =>
        Enum.TryParse<AdminRole>(user.FindFirstValue(ClaimTypes.Role), out var role) ? role : null;
}
