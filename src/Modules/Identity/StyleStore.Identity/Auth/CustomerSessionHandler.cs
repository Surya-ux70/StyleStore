using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;
using StyleStore.Web;

namespace StyleStore.Identity.Auth;

/// <summary>
/// Signs a request in from the ss_session cookie: the hash of the token must match a session that is neither revoked nor
/// expired. Using a session slides its 30-day expiry forward (at most every 10 minutes) and refreshes the cookie.
/// An unknown, revoked or expired cookie simply means "not signed in".
/// </summary>
public sealed class CustomerSessionHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    CommerceDbContext db, IClock clock, SessionCookies cookies)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SessionIdClaim = "sid";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = Request.Cookies[AuthConstants.SessionCookie];
        if (string.IsNullOrEmpty(token) || token.Length > 100)
        {
            return AuthenticateResult.NoResult();
        }

        var hash = CustomerSessions.HashToken(token);
        var now = clock.UtcNow;
        var session = await db.Set<CustomerSession>().AsNoTracking()
            .Where(s => s.TokenHash == hash && s.RevokedAt == null && s.ExpiresAt > now)
            .Select(s => new { s.Id, s.CustomerId, s.LastSeenAt })
            .FirstOrDefaultAsync(Context.RequestAborted);
        if (session is null)
        {
            return AuthenticateResult.NoResult();
        }

        if (now - session.LastSeenAt > AuthConstants.SlideAfter)
        {
            var expires = now + AuthConstants.SessionLifetime;
            await db.Set<CustomerSession>().Where(s => s.Id == session.Id)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(x => x.LastSeenAt, now).SetProperty(x => x.ExpiresAt, expires), Context.RequestAborted);
            cookies.SetSession(Response, token, AuthConstants.SessionLifetime);
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, session.CustomerId.ToString()), new Claim(SessionIdClaim, session.Id.ToString())],
            Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties) =>
        await ApiProblems.Unauthenticated().ExecuteAsync(Context);

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        await ApiProblems.Forbidden().ExecuteAsync(Context);
}
