using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Catalog.Admin;
using StyleStore.Web;

namespace StyleStore.Catalog.Endpoints;

/// <summary>
/// Catalog structure (build plan, admin API reference "Catalog structure"): CRUD /admin/categories + PUT /admin/categories/tree;
/// CRUD /admin/collections, /admin/brands, /admin/size-charts, /admin/product-types. All catalog.write.
/// </summary>
internal static class AdminStructureEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        MapCategories(Group(app, "categories"));
        MapCollections(Group(app, "collections"));
        MapBrands(Group(app, "brands"));
        MapSizeCharts(Group(app, "size-charts"));
        MapProductTypes(Group(app, "product-types"));
    }

    private static RouteGroupBuilder Group(IEndpointRouteBuilder app, string name) =>
        app.MapGroup($"/api/v1/admin/{name}").RequireRateLimiting(PublicRateLimiting.PolicyName);

    private static Guid Actor(ClaimsPrincipal user) => AdminProductEndpoints.ActorId(user);

    private static IResult Result<T>(AdminResult<T> result) => AdminProductEndpoints.ToResult(result);

    private static void MapCategories(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (CategoryAdmin categories, CancellationToken ct) => Results.Ok(await categories.TreeAsync(ct)))
            .RequirePermission(Permissions.CatalogWrite).NeverCache();
        group.MapGet("/{id:guid}", async (Guid id, CategoryAdmin categories, CancellationToken ct) => Result(await categories.GetAsync(id, ct)))
            .RequirePermission(Permissions.CatalogWrite).NeverCache();
        group.MapPost(string.Empty, async (CategoryInput? body, ClaimsPrincipal user, CategoryAdmin categories, CancellationToken ct) =>
                Result(await categories.CreateAsync(Actor(user), body, ct)))
            .RequirePermission(Permissions.CatalogWrite);
        group.MapPut("/tree", async (CategoryTreeInput? body, ClaimsPrincipal user, CategoryAdmin categories, CancellationToken ct) =>
                Result(await categories.SaveTreeAsync(Actor(user), body, ct)))
            .RequirePermission(Permissions.CatalogWrite);
        group.MapPut("/{id:guid}", async (Guid id, CategoryInput? body, ClaimsPrincipal user, CategoryAdmin categories, CancellationToken ct) =>
                Result(await categories.UpdateAsync(Actor(user), id, body, ct)))
            .RequirePermission(Permissions.CatalogWrite);
        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, CategoryAdmin categories, CancellationToken ct) =>
                Result(await categories.DeleteAsync(Actor(user), id, ct)))
            .RequirePermission(Permissions.CatalogWrite);
    }

    private static void MapCollections(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (CollectionAdmin collections, CancellationToken ct) => Results.Ok(await collections.ListAsync(ct)))
            .RequirePermission(Permissions.CatalogWrite).NeverCache();
        group.MapGet("/{id:guid}", async (Guid id, CollectionAdmin collections, CancellationToken ct) => Result(await collections.GetAsync(id, ct)))
            .RequirePermission(Permissions.CatalogWrite).NeverCache();
        group.MapPost(string.Empty, async (CollectionInput? body, ClaimsPrincipal user, CollectionAdmin collections, CancellationToken ct) =>
                Result(await collections.CreateAsync(Actor(user), body, ct)))
            .RequirePermission(Permissions.CatalogWrite);
        group.MapPut("/{id:guid}", async (Guid id, CollectionInput? body, ClaimsPrincipal user, CollectionAdmin collections, CancellationToken ct) =>
                Result(await collections.UpdateAsync(Actor(user), id, body, ct)))
            .RequirePermission(Permissions.CatalogWrite);
        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, CollectionAdmin collections, CancellationToken ct) =>
                Result(await collections.DeleteAsync(Actor(user), id, ct)))
            .RequirePermission(Permissions.CatalogWrite);
    }

    private static void MapBrands(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (BrandAdmin brands, CancellationToken ct) => Results.Ok(await brands.ListAsync(ct)))
            .RequirePermission(Permissions.CatalogWrite).NeverCache();
        group.MapGet("/{id:guid}", async (Guid id, BrandAdmin brands, CancellationToken ct) => Result(await brands.GetAsync(id, ct)))
            .RequirePermission(Permissions.CatalogWrite).NeverCache();
        group.MapPost(string.Empty, async (BrandInput? body, ClaimsPrincipal user, BrandAdmin brands, CancellationToken ct) =>
                Result(await brands.CreateAsync(Actor(user), body, ct)))
            .RequirePermission(Permissions.CatalogWrite);
        group.MapPut("/{id:guid}", async (Guid id, BrandInput? body, ClaimsPrincipal user, BrandAdmin brands, CancellationToken ct) =>
                Result(await brands.UpdateAsync(Actor(user), id, body, ct)))
            .RequirePermission(Permissions.CatalogWrite);
        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, BrandAdmin brands, CancellationToken ct) =>
                Result(await brands.DeleteAsync(Actor(user), id, ct)))
            .RequirePermission(Permissions.CatalogWrite);
    }

    private static void MapSizeCharts(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (SizeChartAdmin charts, CancellationToken ct) => Results.Ok(await charts.ListAsync(ct)))
            .RequirePermission(Permissions.CatalogWrite).NeverCache();
        group.MapGet("/{id:guid}", async (Guid id, SizeChartAdmin charts, CancellationToken ct) => Result(await charts.GetAsync(id, ct)))
            .RequirePermission(Permissions.CatalogWrite).NeverCache();
        group.MapPost(string.Empty, async (SizeChartInput? body, ClaimsPrincipal user, SizeChartAdmin charts, CancellationToken ct) =>
                Result(await charts.CreateAsync(Actor(user), body, ct)))
            .RequirePermission(Permissions.CatalogWrite);
        group.MapPut("/{id:guid}", async (Guid id, SizeChartInput? body, ClaimsPrincipal user, SizeChartAdmin charts, CancellationToken ct) =>
                Result(await charts.UpdateAsync(Actor(user), id, body, ct)))
            .RequirePermission(Permissions.CatalogWrite);
        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, SizeChartAdmin charts, CancellationToken ct) =>
                Result(await charts.DeleteAsync(Actor(user), id, ct)))
            .RequirePermission(Permissions.CatalogWrite);
    }

    private static void MapProductTypes(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (ProductTypeAdmin types, CancellationToken ct) => Results.Ok(await types.ListAsync(ct)))
            .RequirePermission(Permissions.CatalogWrite).NeverCache();
        group.MapGet("/{id:guid}", async (Guid id, ProductTypeAdmin types, CancellationToken ct) => Result(await types.GetAsync(id, ct)))
            .RequirePermission(Permissions.CatalogWrite).NeverCache();
        group.MapPost(string.Empty, async (ProductTypeInput? body, ClaimsPrincipal user, ProductTypeAdmin types, CancellationToken ct) =>
                Result(await types.CreateAsync(Actor(user), body, ct)))
            .RequirePermission(Permissions.CatalogWrite);
        group.MapPut("/{id:guid}", async (Guid id, ProductTypeInput? body, ClaimsPrincipal user, ProductTypeAdmin types, CancellationToken ct) =>
                Result(await types.UpdateAsync(Actor(user), id, body, ct)))
            .RequirePermission(Permissions.CatalogWrite);
        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, ProductTypeAdmin types, CancellationToken ct) =>
                Result(await types.DeleteAsync(Actor(user), id, ct)))
            .RequirePermission(Permissions.CatalogWrite);
    }
}
