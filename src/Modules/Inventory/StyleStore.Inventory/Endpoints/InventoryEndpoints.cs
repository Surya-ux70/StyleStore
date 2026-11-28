using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Inventory.Admin;
using StyleStore.Web;

namespace StyleStore.Inventory.Endpoints;

public sealed record ThresholdBody(int? LowStockThreshold);

/// <summary>/api/v1/admin/inventory (build plan, admin API reference "Inventory"): inventory.write.</summary>
internal static class InventoryEndpoints
{
    public const int MaxCsvBytes = 2 * 1024 * 1024;

    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (string? q, bool? lowStock, string? cursor, int? limit, InventoryAdmin inventory, CancellationToken ct) =>
            {
                try
                {
                    InventoryAdmin.DecodeCursor(cursor);
                }
                catch (FormatException)
                {
                    return ApiProblems.Validation(new Dictionary<string, string[]> { ["cursor"] = ["The cursor is not valid. Start again without it."] });
                }

                return Results.Ok(await inventory.ListAsync(q, lowStock ?? false, cursor, Math.Clamp(limit ?? 50, 1, 200), ct));
            })
            .RequirePermission(Permissions.InventoryWrite)
            .NeverCache();

        group.MapPost("/adjustments", async (AdjustmentInput? body, ClaimsPrincipal user, InventoryAdmin inventory, CancellationToken ct) =>
                ToResult(await inventory.AdjustAsync(ActorId(user), body, ct)))
            .RequirePermission(Permissions.InventoryWrite);

        group.MapPatch("/{variantId:guid}", async (Guid variantId, ThresholdBody? body, ClaimsPrincipal user, InventoryAdmin inventory, CancellationToken ct) =>
                ToResult(await inventory.SetThresholdAsync(ActorId(user), variantId, body?.LowStockThreshold, ct)))
            .RequirePermission(Permissions.InventoryWrite);

        group.MapGet("/export", async (InventoryAdmin inventory, CancellationToken ct) =>
                Results.File(Encoding.UTF8.GetBytes(await inventory.ExportCsvAsync(ct)), "text/csv; charset=utf-8", "inventory.csv"))
            .RequirePermission(Permissions.InventoryWrite)
            .NeverCache();

        // The CSV is the request body (Content-Type text/csv). dryRun defaults to true: nothing changes unless asked.
        group.MapPost("/import", async (HttpRequest request, bool? dryRun, ClaimsPrincipal user, InventoryAdmin inventory, CancellationToken ct) =>
            {
                if (request.ContentLength is > MaxCsvBytes)
                {
                    return ApiProblems.Validation(new Dictionary<string, string[]> { ["file"] = ["The file is larger than 2 MB."] });
                }

                using var reader = new StreamReader(request.Body, Encoding.UTF8);
                var buffer = new char[MaxCsvBytes + 1];
                var read = await reader.ReadBlockAsync(buffer, ct);
                if (read > MaxCsvBytes)
                {
                    return ApiProblems.Validation(new Dictionary<string, string[]> { ["file"] = ["The file is larger than 2 MB."] });
                }

                var result = await inventory.ImportCsvAsync(ActorId(user), new string(buffer, 0, read), dryRun ?? true, ct);
                return result.Outcome switch
                {
                    InventoryOutcome.Ok => Results.Ok(result.Value),
                    _ => ApiProblems.Create(StatusCodes.Status400BadRequest, ApiErrorCodes.ValidationFailed, "The file cannot be imported",
                        new Dictionary<string, object?> { ["errors"] = result.Errors, ["report"] = result.Value }),
                };
            })
            .RequirePermission(Permissions.InventoryWrite);
    }

    private static IResult ToResult<T>(InventoryResult<T> result) => result.Outcome switch
    {
        InventoryOutcome.Ok => Results.Ok(result.Value),
        InventoryOutcome.NotFound => ApiProblems.NotFound("Variant not found"),
        _ => ApiProblems.Validation(result.Errors!),
    };

    private static Guid ActorId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
