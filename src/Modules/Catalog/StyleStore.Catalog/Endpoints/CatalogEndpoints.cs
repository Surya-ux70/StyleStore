using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Catalog.Queries;

namespace StyleStore.Catalog.Endpoints;

/// <summary>Public catalog reads under /api/v1/catalog.</summary>
internal static class CatalogEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/products", async (HttpRequest http, ProductListing listing, CancellationToken ct) =>
        {
            var request = ListingRequestParser.Parse(http.Query, forFacets: false, out var errors);
            if (request is null)
            {
                return ValidationFailed(errors);
            }

            var page = await listing.ListAsync(request, ct);
            return page is null
                ? ValidationFailed(new Dictionary<string, string[]> { ["cursor"] = ["The cursor is not valid. Start again without it."] })
                : Results.Ok(page);
        });

        group.MapGet("/facets", async (HttpRequest http, ProductListing listing, CancellationToken ct) =>
        {
            var request = ListingRequestParser.Parse(http.Query, forFacets: true, out var errors);
            return request is null
                ? ValidationFailed(errors)
                : Results.Ok(await listing.FacetsAsync(request.Filters, ct));
        });

        group.MapGet("/products/{slug}", async (string slug, ProductDetails details, CancellationToken ct) =>
            await details.GetBySlugAsync(slug, ct) is { } product
                ? Results.Ok(product)
                : NotFound("Product not found"));

        group.MapGet("/products/{id}/availability", async (string id, ProductDetails details, CancellationToken ct) =>
            Guid.TryParse(id, out var productId) && await details.GetAvailabilityAsync(productId, ct) is { } result
                ? Results.Ok(result)
                : NotFound("Product not found"));
    }

    /// <summary>RFC 7807 problem details with the stable code NOT_FOUND.</summary>
    private static IResult NotFound(string title) => Results.Problem(
        statusCode: StatusCodes.Status404NotFound,
        title: title,
        type: "https://stylestore.local/errors/not-found",
        extensions: new Dictionary<string, object?> { ["code"] = "NOT_FOUND" });

    /// <summary>RFC 7807 problem details with the stable code VALIDATION_FAILED.</summary>
    private static IResult ValidationFailed(Dictionary<string, string[]> errors) => Results.Problem(
        statusCode: StatusCodes.Status400BadRequest,
        title: "The request is not valid",
        type: "https://stylestore.local/errors/validation-failed",
        extensions: new Dictionary<string, object?> { ["code"] = "VALIDATION_FAILED", ["errors"] = errors });
}
