using System.Security.Claims;
using Microsoft.AspNetCore.Builder;

namespace StyleStore.Web;

/// <summary>
/// Signed-in shoppers (ss_session cookie), for any module's /api/v1/account endpoints. The Identity module registers the
/// scheme and the policy; other modules only need these names. No session gives 401 UNAUTHENTICATED.
/// </summary>
public static class CustomerAuthorization
{
    public const string Scheme = "CustomerSession";

    public const string Policy = "Customer";

    public static TBuilder RequireCustomer<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(Policy);

    /// <summary>The signed-in customer's id (only call this behind <see cref="RequireCustomer{TBuilder}"/>).</summary>
    public static Guid CustomerId(this ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
