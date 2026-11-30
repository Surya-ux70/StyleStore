using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Identity.Customers;
using StyleStore.Web;

namespace StyleStore.Identity.Endpoints;

/// <summary>/api/v1/account/addresses (LLD section 6): GET, POST, PUT /{id}, DELETE /{id}. The group requires a signed-in customer.</summary>
internal static class AddressEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (ClaimsPrincipal user, Addresses addresses, CancellationToken ct) =>
            Results.Ok(new { items = await addresses.ListAsync(user.CustomerId(), ct) })).NeverCache();

        group.MapPost(string.Empty, async (AddressInput? body, ClaimsPrincipal user, Addresses addresses, CancellationToken ct) =>
            ToResult(await addresses.CreateAsync(user.CustomerId(), body, ct)));

        group.MapPut("/{id:guid}", async (Guid id, AddressInput? body, ClaimsPrincipal user, Addresses addresses, CancellationToken ct) =>
            ToResult(await addresses.UpdateAsync(user.CustomerId(), id, body, ct)));

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, Addresses addresses, CancellationToken ct) =>
            await addresses.DeleteAsync(user.CustomerId(), id, ct) ? Results.NoContent() : ApiProblems.NotFound("Address not found"));
    }

    private static IResult ToResult(AddressResult result) => result.Outcome switch
    {
        AddressOutcome.Created => Results.Json(result.Value, statusCode: StatusCodes.Status201Created),
        AddressOutcome.Ok => Results.Ok(result.Value),
        AddressOutcome.NotFound => ApiProblems.NotFound("Address not found"),
        AddressOutcome.Full => ApiProblems.Validation(
            new Dictionary<string, string[]> { ["line1"] = [$"You can save up to {Addresses.MaxAddresses} addresses. Delete one first."] }, "Too many addresses"),
        _ => ApiProblems.Validation(result.Errors!, "Check the address"),
    };
}
