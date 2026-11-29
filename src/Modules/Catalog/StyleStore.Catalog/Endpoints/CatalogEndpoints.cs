using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Catalog.Queries;
using StyleStore.Web;

namespace StyleStore.Catalog.Endpoints;

/// <summary>
/// Public catalog reads under /api/v1/catalog. Listing, facets and product pages are cached (see PublicCaching);
/// availability is live stock and is never cached.
/// </summary>
internal static class CatalogEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/products", async (HttpRequest http, ProductListing listing, CancellationToken ct) =>
        {
            var request = ListingRequestParser.Parse(http.Query, forFacets: false, out var errors);
            if (request is null)
            {
                return ApiProblems.Validation(errors);
            }

            var page = await listing.ListAsync(request, ct);
            return page is null
                ? ApiProblems.Validation(new Dictionary<string, string[]> { ["cursor"] = ["The cursor is not valid. Start again without it."] })
                : Results.Ok(page);
        }).CachePublicly();

        group.MapGet("/facets", async (HttpRequest http, ProductListing listing, CancellationToken ct) =>
        {
            var request = ListingRequestParser.Parse(http.Query, forFacets: true, out var errors);
            return request is null
                ? ApiProblems.Validation(errors)
                : Results.Ok(await listing.FacetsAsync(request.Filters, ct));
        }).CachePublicly();

        // What the listing page at /collections/[slug] shows above the grid (title, breadcrumb, subcategory chips).
        group.MapGet("/listings/{slug}", async (string slug, ListingInfo listings, CancellationToken ct) =>
            await listings.GetAsync(slug, ct) is { } info
                ? Results.Ok(info)
                : ApiProblems.NotFound("Listing not found")).CachePublicly();

        group.MapGet("/products/{slug}", async (string slug, ProductDetails details, CancellationToken ct) =>
            await details.GetBySlugAsync(slug, ct) is { } product
                ? Results.Ok(product)
                : ApiProblems.NotFound("Product not found")).CachePublicly();

        group.MapGet("/products/{id}/availability", async (string id, ProductDetails details, CancellationToken ct) =>
            Guid.TryParse(id, out var productId) && await details.GetAvailabilityAsync(productId, ct) is { } result
                ? Results.Ok(result)
                : ApiProblems.NotFound("Product not found")).NeverCache();
    }
}
