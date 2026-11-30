using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Web;

namespace StyleStore.Cart.Endpoints;

public sealed record AddCartItemRequest(Guid? VariantId, int? Quantity);

public sealed record UpdateCartItemRequest(int? Quantity, Guid? VariantId);

public sealed record ApplyCouponRequest(string? Code);

/// <summary>
/// /api/v1/cart (LLD section 6, auth "cart": a guest's ss_cart cookie or the signed-in customer). Every answer is the whole
/// bag, recomputed on the server; nothing is cached.
/// </summary>
public static class CartEndpoints
{
    public static IEndpointRouteBuilder MapCartEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/cart").NeverCache();

        group.MapGet("", async (HttpContext http, CartQueries queries, CancellationToken ct) =>
            Results.Ok(await queries.GetAsync(await OwnerAsync(http), ct)));

        group.MapPost("/items", async (AddCartItemRequest? body, HttpContext http, CartService carts, CartQueries queries, CartCookie cookie, CancellationToken ct) =>
        {
            if (body?.VariantId is not { } variantId)
            {
                return ApiProblems.Validation(new Dictionary<string, string[]> { ["variantId"] = ["Choose a size."] }, "Choose a size");
            }

            var change = await carts.AddAsync(await OwnerAsync(http), variantId, body.Quantity ?? 1, ct);
            return await AnswerAsync(http, change, queries, cookie, ct);
        }).RequireRateLimiting(PublicRateLimiting.CartPolicyName);

        group.MapPatch("/items/{lineId:guid}", async (Guid lineId, UpdateCartItemRequest? body, HttpContext http, CartService carts, CartQueries queries, CartCookie cookie, CancellationToken ct) =>
        {
            if (body is null || (body.Quantity is null && body.VariantId is null))
            {
                return ApiProblems.Validation(new Dictionary<string, string[]> { ["quantity"] = ["Send a quantity or a size."] }, "Nothing to change");
            }

            var change = await carts.UpdateAsync(await OwnerAsync(http), lineId, body.Quantity, body.VariantId, ct);
            return await AnswerAsync(http, change, queries, cookie, ct);
        }).RequireRateLimiting(PublicRateLimiting.CartPolicyName);

        group.MapDelete("/items/{lineId:guid}", async (Guid lineId, HttpContext http, CartService carts, CartQueries queries, CartCookie cookie, CancellationToken ct) =>
            await AnswerAsync(http, await carts.RemoveAsync(await OwnerAsync(http), lineId, ct), queries, cookie, ct))
            .RequireRateLimiting(PublicRateLimiting.CartPolicyName);

        group.MapPost("/coupon", async (ApplyCouponRequest? body, HttpContext http, CartCoupons coupons, CartQueries queries, CancellationToken ct) =>
        {
            var change = await coupons.ApplyAsync(await OwnerAsync(http), body?.Code, ct);
            return change.Error is { } error
                ? ApiProblems.Create(StatusCodes.Status400BadRequest, ApiErrorCodes.CouponInvalid, error)
                : Results.Ok(await queries.GetAsync(change.CartId!.Value, ct));
        }).RequireRateLimiting(PublicRateLimiting.CartPolicyName);

        group.MapDelete("/coupon", async (HttpContext http, CartCoupons coupons, CartQueries queries, CancellationToken ct) =>
        {
            var cartId = await coupons.RemoveAsync(await OwnerAsync(http), ct);
            return Results.Ok(cartId is null ? CartResponse.Empty : await queries.GetAsync(cartId.Value, ct));
        }).RequireRateLimiting(PublicRateLimiting.CartPolicyName);

        return app;
    }

    /// <summary>The signed-in customer when there is a valid session; otherwise the guest and their cookie.</summary>
    internal static async Task<CartOwner> OwnerAsync(HttpContext http)
    {
        var auth = await http.AuthenticateAsync(CustomerAuthorization.Scheme);
        return auth.Succeeded && auth.Principal is { } user
            ? new CartOwner(user.CustomerId(), null)
            : new CartOwner(null, CartCookie.Read(http.Request));
    }

    internal static async Task<IResult> AnswerAsync(HttpContext http, CartChange change, CartQueries queries, CartCookie cookie, CancellationToken ct)
    {
        switch (change.Error)
        {
            case CartError.None:
                if (change.CreatedCartId is { } created)
                {
                    cookie.Write(http.Response, created);
                }
                else if (change.CartId is { } cartId && CartCookie.Read(http.Request) == cartId)
                {
                    cookie.Write(http.Response, cartId); // keeps a guest bag's cookie as long-lived as the bag
                }

                return Results.Ok(await queries.GetAsync(change.CartId!.Value, ct));
            case CartError.InvalidQuantity:
                return ApiProblems.Validation(
                    new Dictionary<string, string[]> { ["quantity"] = [$"You can have 1 to {CartRules.MaxQuantity} of each item."] }, "Check the quantity");
            case CartError.UnknownVariant:
                return ApiProblems.Validation(new Dictionary<string, string[]> { ["variantId"] = ["This item is not available."] }, "This item is not available");
            case CartError.Full:
                return ApiProblems.Validation(
                    new Dictionary<string, string[]> { ["variantId"] = [$"Your bag can hold up to {CartRules.MaxLines} different items."] }, "Your bag is full");
            case CartError.LineNotFound:
                return ApiProblems.NotFound("This item is no longer in your bag");
            default:
                var title = change.Available <= 0 ? "This size just sold out" : $"Only {change.Available} left in this size";
                return ApiProblems.Create(StatusCodes.Status409Conflict, ApiErrorCodes.OutOfStock, title,
                    new Dictionary<string, object?> { ["available"] = change.Available });
        }
    }
}
