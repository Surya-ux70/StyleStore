using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Catalog.Queries;
using StyleStore.Web;

namespace StyleStore.Catalog.Endpoints;

/// <summary>GET /api/v1/account/wishlist: the saved products as cards. Adding and removing are mapped by the Identity module.</summary>
internal static class AccountEndpoints
{
    public static void MapWishlist(RouteGroupBuilder group) =>
        group.MapGet(string.Empty, async (ClaimsPrincipal user, WishlistCards wishlist, CancellationToken ct) =>
            Results.Ok(await wishlist.GetAsync(user.CustomerId(), ct))).NeverCache();
}
