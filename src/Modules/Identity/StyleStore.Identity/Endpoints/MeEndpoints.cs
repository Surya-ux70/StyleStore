using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Identity.Customers;
using StyleStore.Web;

namespace StyleStore.Identity.Endpoints;

/// <summary>/api/v1/me: the signed-in customer's own profile. The group requires a customer session.</summary>
internal static class MeEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (ClaimsPrincipal user, CustomerAccounts accounts, CancellationToken ct) =>
            await accounts.GetProfileAsync(CustomerId(user), ct) is { } profile ? Results.Ok(profile) : ApiProblems.Unauthenticated())
            .NeverCache();

        group.MapPatch(string.Empty, async (JsonElement body, ClaimsPrincipal user, CustomerAccounts accounts, CancellationToken ct) =>
        {
            var changes = ProfileUpdate.Parse(body, out var errors);
            if (changes is null)
            {
                return ApiProblems.Validation(errors);
            }

            var result = await accounts.UpdateProfileAsync(CustomerId(user), changes, ct);
            if (result.EmailInUse)
            {
                return ApiProblems.Validation(new Dictionary<string, string[]> { ["email"] = ["This email is already linked to another account."] });
            }

            return result.Profile is { } profile ? Results.Ok(profile) : ApiProblems.Unauthenticated();
        });
    }

    private static Guid CustomerId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
