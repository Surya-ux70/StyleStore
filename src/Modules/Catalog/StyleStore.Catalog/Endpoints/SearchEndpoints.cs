using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Catalog.Queries;
using StyleStore.Web;

namespace StyleStore.Catalog.Endpoints;

/// <summary>/api/v1/search/suggest (LLD). It lives in the Catalog module until a Search module exists. Navigation moved to Content.</summary>
internal static class SearchEndpoints
{
    public static void MapSearch(RouteGroupBuilder group) =>
        group.MapGet("/suggest", async (string? q, SearchSuggestions suggestions, CancellationToken ct) =>
            Results.Ok(await suggestions.SuggestAsync(q, ct))).CachePublicly();
}
