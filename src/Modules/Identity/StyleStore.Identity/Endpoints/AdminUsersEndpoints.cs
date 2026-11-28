using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Identity.Admin;
using StyleStore.Web;

namespace StyleStore.Identity.Endpoints;

public sealed record InviteAdminBody(string? Email, string? Role);

/// <summary>/api/v1/admin/users (build plan, admin API reference): owner only.</summary>
internal static class AdminUsersEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (AdminUsersService users, CancellationToken ct) => Results.Ok(new { items = await users.ListAsync(ct) }))
            .RequirePermission(Permissions.AdminsManage)
            .NeverCache();

        group.MapPost(string.Empty, async (InviteAdminBody? body, ClaimsPrincipal user, AdminUsersService users, CancellationToken ct) =>
                ToResult(await users.InviteAsync(ActorId(user), body?.Email, body?.Role, ct)))
            .RequirePermission(Permissions.AdminsManage);

        group.MapPatch("/{id:guid}", async (Guid id, JsonElement body, ClaimsPrincipal user, AdminUsersService users, CancellationToken ct) =>
            {
                if (!TryReadPatch(body, out var role, out var isActive, out var errors))
                {
                    return ApiProblems.Validation(errors);
                }

                return ToResult(await users.UpdateAsync(ActorId(user), id, role, isActive, ct));
            })
            .RequirePermission(Permissions.AdminsManage);

        group.MapPost("/{id:guid}/reset-2fa", async (Guid id, ClaimsPrincipal user, AdminUsersService users, CancellationToken ct) =>
                ToResult(await users.ResetTwoFactorAsync(ActorId(user), id, ct)))
            .RequirePermission(Permissions.AdminsManage);
    }

    private static IResult ToResult(AdminUserResult result) => result.Outcome switch
    {
        AdminUserOutcome.Ok when result.Created => Results.Json(result.User, statusCode: StatusCodes.Status201Created),
        AdminUserOutcome.Ok => Results.Ok(result.User),
        AdminUserOutcome.NotFound => ApiProblems.NotFound("Admin not found"),
        _ => ApiProblems.Validation(new Dictionary<string, string[]> { [result.Field!] = [result.Problem!] }),
    };

    /// <summary>Only role and isActive may be sent; anything else is refused by name.</summary>
    private static bool TryReadPatch(JsonElement body, out string? role, out bool? isActive, out Dictionary<string, string[]> errors)
    {
        role = null;
        isActive = null;
        errors = [];
        if (body.ValueKind != JsonValueKind.Object)
        {
            errors["body"] = ["Send a JSON object with role and/or isActive."];
            return false;
        }

        foreach (var property in body.EnumerateObject())
        {
            switch (property.Name.ToLowerInvariant())
            {
                case "role" when property.Value.ValueKind == JsonValueKind.String:
                    role = property.Value.GetString();
                    break;
                case "isactive" when property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    isActive = property.Value.GetBoolean();
                    break;
                case "role" or "isactive":
                    errors[property.Name] = ["Wrong type: role is text, isActive is true or false."];
                    break;
                default:
                    errors[property.Name] = ["This field does not exist or cannot be changed here."];
                    break;
            }
        }

        return errors.Count == 0;
    }

    private static Guid ActorId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
