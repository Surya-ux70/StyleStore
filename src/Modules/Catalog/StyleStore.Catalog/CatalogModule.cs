using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Catalog.Admin;
using StyleStore.Catalog.Endpoints;
using StyleStore.Catalog.Infrastructure;
using StyleStore.Catalog.Queries;
using StyleStore.Persistence;
using StyleStore.Web;

namespace StyleStore.Catalog;

/// <summary>
/// Placeholder module that proves the module pattern: each module exposes
/// <c>AddX(services)</c> and <c>MapX(app)</c>, and nothing else is public.
/// Real catalog code arrives in milestone M1.
/// </summary>
public static class CatalogModule
{
    public static IServiceCollection AddCatalog(this IServiceCollection services)
    {
        services.AddSingleton<IModelContribution, CatalogModelContribution>();
        services.AddScoped<FacetProjector>();
        services.AddScoped<ProductSearch>();
        services.AddScoped<ProductListing>();
        services.AddScoped<ProductDetails>();
        services.AddScoped<SearchSuggestions>();
        services.AddScoped<ListingInfo>();
        services.AddScoped<WishlistCards>();
        services.AddScoped<ProductAdmin>();
        services.AddScoped<VariantMatrix>();
        services.AddScoped<MediaAdmin>();
        services.AddScoped<CategoryAdmin>();
        services.AddScoped<CollectionAdmin>();
        services.AddScoped<CollectionMaterialiser>();
        services.AddScoped<BrandAdmin>();
        services.AddScoped<SizeChartAdmin>();
        services.AddScoped<ProductTypeAdmin>();
        services.AddScoped<ProductImport>();
        services.AddScoped<IOutboxHandler, ProductChangedHandler>();
        services.AddScoped<IOutboxHandler, CatalogStructureChangedHandler>();
        services.AddJobHandler<RebuildFacetsHandler>(RebuildFacetsHandler.Type, TimeSpan.FromMinutes(1), maxConcurrency: 4);
        services.AddJobHandler<RefreshCollectionsHandler>(RefreshCollectionsHandler.Type, TimeSpan.FromMinutes(2), maxConcurrency: 1);
        services.AddRecurringJob(RefreshCollectionsHandler.Type, RefreshCollectionsHandler.Every);
        return services;
    }

    public static IEndpointRouteBuilder MapCatalog(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/catalog").RequireRateLimiting(PublicRateLimiting.PolicyName);
        group.MapGet("/ping", () => Results.Ok(new { module = "catalog", status = "ok" }));
        CatalogEndpoints.Map(group);
        SearchEndpoints.MapSearch(app.MapGroup("/api/v1/search").RequireRateLimiting(PublicRateLimiting.PolicyName));
        AccountEndpoints.MapWishlist(app.MapGroup("/api/v1/account/wishlist").RequireCustomer().RequireRateLimiting(PublicRateLimiting.PolicyName));

        // Admin: every endpoint declares its permission.
        AdminProductEndpoints.Map(app.MapGroup("/api/v1/admin/products").RequireRateLimiting(PublicRateLimiting.PolicyName));
        AdminMediaEndpoints.Map(app.MapGroup("/api/v1/admin/media").RequireRateLimiting(PublicRateLimiting.PolicyName));
        AdminStructureEndpoints.Map(app);
        return app;
    }
}
