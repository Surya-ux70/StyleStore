using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Catalog.Admin;
using StyleStore.Catalog.Domain;
using StyleStore.Web;

namespace StyleStore.Catalog.Endpoints;

public sealed record CompleteBody(Guid[]? MediaIds);

/// <summary>/api/v1/admin/media (build plan 7.3, admin API "Media"): media.write.</summary>
internal static class AdminMediaEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/presign", async (PresignInput? body, ClaimsPrincipal user, MediaAdmin media, CancellationToken ct) =>
            {
                var result = await media.PresignAsync(AdminProductEndpoints.ActorId(user), body, ct);
                return result.Outcome == AdminOutcome.Ok ? Results.Ok(new { items = result.Value }) : AdminProductEndpoints.ToResult(result);
            })
            .RequirePermission(Permissions.MediaWrite);

        group.MapPost("/complete", async (CompleteBody? body, ClaimsPrincipal user, MediaAdmin media, CancellationToken ct) =>
            {
                var result = await media.CompleteAsync(AdminProductEndpoints.ActorId(user), body?.MediaIds, ct);
                return result.Outcome == AdminOutcome.Ok ? Results.Ok(new { items = result.Value }) : AdminProductEndpoints.ToResult(result);
            })
            .RequirePermission(Permissions.MediaWrite);

        // ?ids=a,b,c for the editor's polling, or ?purpose=banner for the library.
        group.MapGet(string.Empty, async (string? ids, string? purpose, int? limit, MediaAdmin media, CancellationToken ct) =>
            {
                if (!string.IsNullOrWhiteSpace(ids))
                {
                    var parsed = ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parsed.Length > 100 || parsed.Any(p => !Guid.TryParse(p, out _)))
                    {
                        return ApiProblems.Validation(new Dictionary<string, string[]> { ["ids"] = ["Up to 100 media ids, separated by commas."] });
                    }

                    return Results.Ok(new { items = await media.StatesAsync([.. parsed.Select(Guid.Parse)], ct) });
                }

                if (!Enum.TryParse<MediaPurpose>(purpose, ignoreCase: true, out var parsedPurpose) || int.TryParse(purpose, out _))
                {
                    return ApiProblems.Validation(new Dictionary<string, string[]> { ["purpose"] = ["Send ids, or purpose (product, banner, look or article)."] });
                }

                return Results.Ok(new { items = await media.LibraryAsync(parsedPurpose, Math.Clamp(limit ?? 50, 1, 200), ct) });
            })
            .RequirePermission(Permissions.MediaWrite)
            .NeverCache();

        group.MapPatch("/{id:guid}", async (Guid id, MediaPatch? body, ClaimsPrincipal user, MediaAdmin media, CancellationToken ct) =>
                AdminProductEndpoints.ToResult(await media.PatchAsync(AdminProductEndpoints.ActorId(user), id, body, ct)))
            .RequirePermission(Permissions.MediaWrite);

        group.MapPost("/reorder", async (ReorderInput? body, ClaimsPrincipal user, MediaAdmin media, CancellationToken ct) =>
            {
                var result = await media.ReorderAsync(AdminProductEndpoints.ActorId(user), body, ct);
                return result.Outcome == AdminOutcome.Ok ? Results.Ok(new { items = result.Value }) : AdminProductEndpoints.ToResult(result);
            })
            .RequirePermission(Permissions.MediaWrite);

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, MediaAdmin media, CancellationToken ct) =>
                AdminProductEndpoints.ToResult(await media.DeleteAsync(AdminProductEndpoints.ActorId(user), id, ct)))
            .RequirePermission(Permissions.MediaWrite);

        group.MapPost("/{id:guid}/retry", async (Guid id, ClaimsPrincipal user, MediaAdmin media, CancellationToken ct) =>
                AdminProductEndpoints.ToResult(await media.RetryAsync(AdminProductEndpoints.ActorId(user), id, ct)))
            .RequirePermission(Permissions.MediaWrite);
    }
}
