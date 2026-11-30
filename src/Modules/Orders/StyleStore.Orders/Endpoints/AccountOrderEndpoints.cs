using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Web;

namespace StyleStore.Orders.Endpoints;

/// <summary>
/// /api/v1/account/orders for signed-in customers. M5: the order detail (LLD: GET /account/orders/{number}), used by the order
/// success page, and the COD confirmation (POST /account/orders/{number}/confirm, not in the LLD table; added for the
/// "customer confirms through a link" step of LLD section 9). The order list arrives in M6.
/// </summary>
public static class AccountOrderEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/{number}", async (string number, ClaimsPrincipal user, OrderQueries orders, CancellationToken ct) =>
            await orders.GetAsync(user.CustomerId(), number, ct) is { } order ? Results.Ok(order) : ApiProblems.NotFound("Order not found")).NeverCache();

        group.MapPost("/{number}/confirm", async (string number, ClaimsPrincipal user, OrderQueries orders, CancellationToken ct) =>
            await orders.ConfirmCodAsync(user.CustomerId(), number, ct) is { } status ? Results.Ok(new { number = number.ToUpperInvariant(), status }) : ApiProblems.NotFound("Order not found"));
    }
}
