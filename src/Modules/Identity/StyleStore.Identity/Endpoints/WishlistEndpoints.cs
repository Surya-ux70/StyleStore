using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Identity.Customers;
using StyleStore.Web;

namespace StyleStore.Identity.Endpoints;

public sealed record WishlistAddBody(Guid? ProductId);

/// <summary>
/// POST /api/v1/account/wishlist {productId} and DELETE /api/v1/account/wishlist/{productId} (LLD section 6). GET, which
/// returns product cards, is mapped by the Catalog module. The group requires a signed-in customer.
/// </summary>
internal static class WishlistEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost(string.Empty, async (WishlistAddBody? body, ClaimsPrincipal user, Wishlist wishlist, CancellationToken ct) =>
        {
            if (body?.ProductId is not { } productId || productId == Guid.Empty)
            {
                return Invalid("Choose a product.");
            }

            var (outcome, addedAt) = await wishlist.AddAsync(user.CustomerId(), productId, ct);
            return outcome switch
            {
                WishlistOutcome.Added => Results.Json(new { productId, addedAt }, statusCode: StatusCodes.Status201Created),
                WishlistOutcome.AlreadyThere => Results.Ok(new { productId, addedAt }),
                WishlistOutcome.UnknownProduct => ApiProblems.NotFound("Product not found"),
                _ => Invalid($"Your wishlist is full ({Wishlist.MaxItems} products). Remove something first."),
            };
        });

        group.MapDelete("/{productId:guid}", async (Guid productId, ClaimsPrincipal user, Wishlist wishlist, CancellationToken ct) =>
        {
            await wishlist.RemoveAsync(user.CustomerId(), productId, ct);
            return Results.NoContent();
        });
    }

    private static IResult Invalid(string message) =>
        ApiProblems.Validation(new Dictionary<string, string[]> { ["productId"] = [message] });
}
