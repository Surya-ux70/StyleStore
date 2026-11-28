using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Catalog.Queries;
using StyleStore.Web;

namespace StyleStore.Catalog.Endpoints;

/// <summary>
/// /api/v1/search/suggest and /api/v1/content/navigation. They live in the Catalog module until a Search or
/// Content module exists; the paths are the ones in the LLD.
/// </summary>
internal static class SearchAndContentEndpoints
{
    public static void MapSearch(RouteGroupBuilder group) =>
        group.MapGet("/suggest", async (string? q, SearchSuggestions suggestions, CancellationToken ct) =>
            Results.Ok(await suggestions.SuggestAsync(q, ct))).CachePublicly();

    public static void MapContent(RouteGroupBuilder group) =>
        group.MapGet("/navigation", async (NavigationMenu navigation, CancellationToken ct) =>
            Results.Ok(await navigation.GetAsync(ct))).CachePublicly();
}
