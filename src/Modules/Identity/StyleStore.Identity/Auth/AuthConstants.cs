using StyleStore.Web;

namespace StyleStore.Identity.Auth;

public static class AuthConstants
{
    public const string CustomerScheme = CustomerAuthorization.Scheme;

    /// <summary>Authorization policy for endpoints that need a signed-in customer.</summary>
    public const string CustomerPolicy = CustomerAuthorization.Policy;

    public const string SessionCookie = "ss_session";
    public const string CsrfCookie = "ss_csrf";
    public const string CsrfHeader = "X-CSRF-Token";

    /// <summary>A session is good for 30 days after its last use.</summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);

    /// <summary>The expiry is pushed forward at most this often, so reads do not become writes.</summary>
    public static readonly TimeSpan SlideAfter = TimeSpan.FromMinutes(10);

    // ----- admins: a separate scheme, cookie and set of rules, never shared with customers -----
    public const string AdminScheme = AdminAuthorization.Scheme;

    /// <summary>Authorization policy for endpoints that need any signed-in admin.</summary>
    public const string AdminPolicy = "Admin";

    public const string AdminCookie = "ss_admin";

    /// <summary>Long-lived marker of a browser an admin has used before (for the new-device email).</summary>
    public const string AdminDeviceCookie = "ss_admin_device";

    /// <summary>An admin session ends 8 hours after sign-in, however busy.</summary>
    public static readonly TimeSpan AdminSessionLifetime = TimeSpan.FromHours(8);

    /// <summary>... and after 30 minutes without a request.</summary>
    public static readonly TimeSpan AdminIdleTimeout = TimeSpan.FromMinutes(30);

    /// <summary>Last-seen is updated at most this often (well inside the idle timeout).</summary>
    public static readonly TimeSpan AdminTouchAfter = TimeSpan.FromMinutes(1);

    /// <summary>Time to finish the second step (or set up an authenticator) after the password was accepted.</summary>
    public static readonly TimeSpan AdminChallengeLifetime = TimeSpan.FromMinutes(10);

    public const int AdminMaxFailedAttempts = 5;
    public static readonly TimeSpan AdminLockFor = TimeSpan.FromMinutes(15);
}
