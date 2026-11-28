using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace StyleStore.Identity.Auth;

/// <summary>
/// Writes the sign-in cookies with one set of flags: HttpOnly (scripts cannot read them), SameSite=Lax, path /,
/// and Secure everywhere except local development (see <see cref="AuthOptions.CookieSecure"/>).
/// </summary>
public sealed class SessionCookies(IOptions<AuthOptions> options, IHostEnvironment environment)
{
    private bool Secure => options.Value.CookieSecure ?? !SmsOptionsValidator.IsLocal(environment);

    public void SetSession(HttpResponse response, string token, TimeSpan lifetime) =>
        response.Cookies.Append(AuthConstants.SessionCookie, token, Options(lifetime));

    public void ClearSession(HttpResponse response) =>
        response.Cookies.Delete(AuthConstants.SessionCookie, Options(null));

    public void SetCsrf(HttpResponse response, string token) =>
        response.Cookies.Append(AuthConstants.CsrfCookie, token, Options(null));

    /// <summary>The admin cookie is SameSite=Strict: the admin is only ever used from its own pages.</summary>
    public void SetAdmin(HttpResponse response, string token) =>
        response.Cookies.Append(AuthConstants.AdminCookie, token, Options(AuthConstants.AdminSessionLifetime, SameSiteMode.Strict));

    public void ClearAdmin(HttpResponse response) =>
        response.Cookies.Delete(AuthConstants.AdminCookie, Options(null, SameSiteMode.Strict));

    public void SetAdminDevice(HttpResponse response, string token) =>
        response.Cookies.Append(AuthConstants.AdminDeviceCookie, token, Options(TimeSpan.FromDays(365), SameSiteMode.Strict));

    private CookieOptions Options(TimeSpan? lifetime, SameSiteMode sameSite = SameSiteMode.Lax) => new()
    {
        HttpOnly = true,
        Secure = Secure,
        SameSite = sameSite,
        Path = "/",
        IsEssential = true,
        MaxAge = lifetime,
    };
}
