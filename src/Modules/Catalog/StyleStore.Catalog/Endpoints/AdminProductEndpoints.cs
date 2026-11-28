using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using StyleStore.Catalog.Admin;
using StyleStore.Catalog.Domain;
using StyleStore.Catalog.Queries;
using StyleStore.Persistence;
using StyleStore.Web;

namespace StyleStore.Catalog.Endpoints;

public sealed record BulkStatusBody(Guid[]? Ids, string? Action);

/// <summary>/api/v1/admin/products (build plan, admin API reference "Products"): catalog.write.</summary>
internal static class AdminProductEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (string? q, string? status, Guid? categoryId, string? stock, string? cursor, int? limit, ProductAdmin products, CancellationToken ct) =>
            {
                var errors = new Dictionary<string, string[]>();
                if (status is not null && status is not ("draft" or "active" or "archived"))
                {
                    errors["status"] = ["status must be draft, active or archived."];
                }

                if (stock is not null && stock is not ("in" or "low" or "out"))
                {
                    errors["stock"] = ["stock must be in, low or out."];
                }

                try
                {
                    ProductAdmin.DecodeCursor(cursor);
                }
                catch (FormatException)
                {
                    errors["cursor"] = ["The cursor is not valid. Start again without it."];
                }

                if (errors.Count > 0)
                {
                    return ApiProblems.Validation(errors);
                }

                var take = Math.Clamp(limit ?? ProductAdmin.DefaultLimit, 1, ProductAdmin.MaxLimit);
                return Results.Ok(await products.ListAsync(new ProductListQuery(q, status, categoryId, stock, cursor, take), ct));
            })
            .RequirePermission(Permissions.CatalogWrite)
            .NeverCache();

        group.MapPost(string.Empty, async (ProductDetailsInput? body, ClaimsPrincipal user, ProductAdmin products, CancellationToken ct) =>
                ToResult(await products.CreateAsync(ActorId(user), body, ct)))
            .RequirePermission(Permissions.CatalogWrite);

        group.MapGet("/{id:guid}", async (Guid id, ProductAdmin products, CancellationToken ct) =>
                await products.GetAsync(id, ct) is { } product ? Results.Ok(product) : ApiProblems.NotFound("Product not found"))
            .RequirePermission(Permissions.CatalogWrite)
            .NeverCache();

        group.MapPut("/{id:guid}", async (Guid id, ProductDetailsInput? body, ClaimsPrincipal user, ProductAdmin products, CancellationToken ct) =>
                ToResult(await products.UpdateAsync(ActorId(user), id, body, ct)))
            .RequirePermission(Permissions.CatalogWrite);

        foreach (var (path, action) in new[] { ("publish", StatusAction.Publish), ("unpublish", StatusAction.Unpublish), ("archive", StatusAction.Archive) })
        {
            group.MapPost($"/{{id:guid}}/{path}", async (Guid id, ClaimsPrincipal user, ProductAdmin products, CancellationToken ct) =>
                    ToResult(await products.ChangeStatusAsync(ActorId(user), id, action, ct)))
                .RequirePermission(Permissions.CatalogWrite);
        }

        group.MapPost("/bulk-status", async (BulkStatusBody? body, ClaimsPrincipal user, ProductAdmin products, CancellationToken ct) =>
            {
                if (body?.Ids is not { Length: > 0 and <= 200 } ids)
                {
                    return ApiProblems.Validation(new Dictionary<string, string[]> { ["ids"] = ["Send 1 to 200 product ids."] });
                }

                if (!Enum.TryParse<StatusAction>(body.Action, ignoreCase: true, out var action) || int.TryParse(body.Action, out _))
                {
                    return ApiProblems.Validation(new Dictionary<string, string[]> { ["action"] = ["action must be publish, unpublish or archive."] });
                }

                return Results.Ok(new { results = await products.BulkStatusAsync(ActorId(user), ids, action, ct) });
            })
            .RequirePermission(Permissions.CatalogWrite);

        // CSV in the request body (text/csv). dryRun defaults to true: nothing is created unless asked.
        group.MapPost("/import", async (HttpRequest request, bool? dryRun, ClaimsPrincipal user, ProductImport import, CancellationToken ct) =>
            {
                const int MaxBytes = 2 * 1024 * 1024;
                var tooBig = ApiProblems.Validation(new Dictionary<string, string[]> { ["file"] = ["The file is larger than 2 MB."] });
                if (request.ContentLength is > MaxBytes)
                {
                    return tooBig;
                }

                using var reader = new StreamReader(request.Body, System.Text.Encoding.UTF8);
                var buffer = new char[MaxBytes + 1];
                var read = await reader.ReadBlockAsync(buffer, ct);
                if (read > MaxBytes)
                {
                    return tooBig;
                }

                var result = await import.RunAsync(ActorId(user), new string(buffer, 0, read), dryRun ?? true, ct);
                return result.Outcome == AdminOutcome.Ok
                    ? Results.Ok(result.Value)
                    : ApiProblems.Create(StatusCodes.Status400BadRequest, ApiErrorCodes.ValidationFailed, "The file cannot be imported",
                        new Dictionary<string, object?> { ["errors"] = result.Errors, ["report"] = result.Value });
            })
            .RequirePermission(Permissions.CatalogWrite);

        group.MapPost("/{id:guid}/colours", async (Guid id, ColourInput? body, ClaimsPrincipal user, VariantMatrix matrix, CancellationToken ct) =>
                ToResult(await matrix.AddColourAsync(ActorId(user), id, body, ct)))
            .RequirePermission(Permissions.CatalogWrite);

        group.MapPut("/{id:guid}/colours/{colourId:guid}", async (Guid id, Guid colourId, ColourInput? body, ClaimsPrincipal user, VariantMatrix matrix, CancellationToken ct) =>
                ToResult(await matrix.UpdateColourAsync(ActorId(user), id, colourId, body, ct)))
            .RequirePermission(Permissions.CatalogWrite);

        group.MapDelete("/{id:guid}/colours/{colourId:guid}", async (Guid id, Guid colourId, ClaimsPrincipal user, VariantMatrix matrix, CancellationToken ct) =>
                ToResult(await matrix.DeleteColourAsync(ActorId(user), id, colourId, ct)))
            .RequirePermission(Permissions.CatalogWrite);

        group.MapPut("/{id:guid}/variants", async (Guid id, VariantMatrixInput? body, ClaimsPrincipal user, VariantMatrix matrix, CancellationToken ct) =>
                ToResult(await matrix.SaveMatrixAsync(ActorId(user), id, body, ct)))
            .RequirePermission(Permissions.CatalogWrite);

        // The storefront product page for any status, so a draft can be checked before it goes live.
        group.MapGet("/{id:guid}/preview", async (Guid id, CommerceDbContext db, ProductDetails details, CancellationToken ct) =>
                await db.Set<Product>().Where(p => p.Id == id).Select(p => p.Slug).FirstOrDefaultAsync(ct) is { } slug
                && await details.GetBySlugAsync(slug, ct, anyStatus: true) is { } detail
                    ? Results.Ok(detail)
                    : ApiProblems.NotFound("Product not found"))
            .RequirePermission(Permissions.CatalogWrite)
            .NeverCache();
    }

    internal static IResult ToResult<T>(AdminResult<T> result) => result.Outcome switch
    {
        AdminOutcome.Created => Results.Json(result.Value, statusCode: StatusCodes.Status201Created),
        AdminOutcome.Ok => Results.Ok(result.Value),
        AdminOutcome.NotFound => ApiProblems.NotFound("Not found"),
        _ => ApiProblems.Validation(result.Errors!),
    };

    internal static Guid ActorId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
