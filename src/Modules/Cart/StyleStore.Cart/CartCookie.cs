using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using StyleStore.SharedKernel;

namespace StyleStore.Cart;

/// <summary>
/// The ss_cart cookie (LLD section 4): HttpOnly, SameSite=Lax, path /, holding a guest bag's id. Secure follows the
/// sign-in cookies (Auth__CookieSecure; unset means yes everywhere except Development and Testing).
/// </summary>
public sealed class CartCookie(IConfiguration configuration, IHostEnvironment environment)
{
    private bool Secure => configuration.GetValue<bool?>("Auth:CookieSecure")
        ?? !(environment.IsDevelopment() || environment.IsEnvironment("Testing"));

    public static Guid? Read(HttpRequest request) =>
        Guid.TryParse(request.Cookies[GuestCartCookie.Name], out var id) ? id : null;

    public void Write(HttpResponse response, Guid cartId) =>
        response.Cookies.Append(GuestCartCookie.Name, cartId.ToString(), new CookieOptions
        {
            HttpOnly = true,
            Secure = Secure,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            IsEssential = true,
            MaxAge = CartRules.GuestLifetime,
        });
}
