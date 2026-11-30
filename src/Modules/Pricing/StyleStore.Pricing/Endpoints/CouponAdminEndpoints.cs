using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Pricing.Admin;
using StyleStore.Web;

namespace StyleStore.Pricing.Endpoints;

/// <summary>/api/v1/admin/coupons (commerce.write): list, create, pause or resume, usage report.</summary>
public static class CouponAdminEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (CouponAdmin coupons, CancellationToken ct) => Results.Ok(new { items = await coupons.ListAsync(ct) }))
            .RequirePermission(Permissions.CommerceWrite).NeverCache();

        group.MapPost(string.Empty, async (CouponInput? body, ClaimsPrincipal user, CouponAdmin coupons, CancellationToken ct) =>
                ToResult(await coupons.CreateAsync(ActorId(user), body, ct)))
            .RequirePermission(Permissions.CommerceWrite);

        group.MapPatch("/{code}", async (string code, CouponStatusInput? body, ClaimsPrincipal user, CouponAdmin coupons, CancellationToken ct) =>
                ToResult(await coupons.SetActiveAsync(ActorId(user), code, body, ct)))
            .RequirePermission(Permissions.CommerceWrite);

        group.MapGet("/{code}/usage", async (string code, CouponAdmin coupons, CancellationToken ct) =>
                await coupons.UsageAsync(code, ct) is { } usage ? Results.Ok(usage) : ApiProblems.NotFound("Coupon not found"))
            .RequirePermission(Permissions.CommerceWrite).NeverCache();
    }

    private static IResult ToResult<T>(CouponAdminResult<T> result) => result.Outcome switch
    {
        CouponAdminOutcome.Created => Results.Json(result.Value, statusCode: StatusCodes.Status201Created),
        CouponAdminOutcome.Ok => Results.Ok(result.Value),
        CouponAdminOutcome.NotFound => ApiProblems.NotFound("Coupon not found"),
        _ => ApiProblems.Validation(result.Errors!),
    };

    private static Guid ActorId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
