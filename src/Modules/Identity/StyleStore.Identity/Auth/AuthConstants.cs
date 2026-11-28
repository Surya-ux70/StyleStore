namespace StyleStore.Identity.Auth;

public static class AuthConstants
{
    public const string CustomerScheme = "CustomerSession";

    /// <summary>Authorization policy for endpoints that need a signed-in customer.</summary>
    public const string CustomerPolicy = "Customer";

    public const string SessionCookie = "ss_session";
    public const string CsrfCookie = "ss_csrf";
    public const string CsrfHeader = "X-CSRF-Token";

    /// <summary>A session is good for 30 days after its last use.</summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);

    /// <summary>The expiry is pushed forward at most this often, so reads do not become writes.</summary>
    public static readonly TimeSpan SlideAfter = TimeSpan.FromMinutes(10);
}
