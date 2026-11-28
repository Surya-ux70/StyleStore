using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StyleStore.Content.Admin;
using StyleStore.Content.Public;
using StyleStore.Web;

namespace StyleStore.Content.Endpoints;

/// <summary>
/// Public: GET /content/navigation and /content/pages/{key} (LLD section 9). Admin (content.write): CRUD /admin/pages,
/// POST /admin/pages/{key}/publish, GET /admin/pages/{key}/preview, GET/PUT /admin/navigation.
/// </summary>
internal static class ContentEndpoints
{
    public static void MapPublic(RouteGroupBuilder group)
    {
        group.MapGet("/navigation", async (NavigationMenu navigation, CancellationToken ct) => Results.Ok(await navigation.GetAsync(ct)))
            .CachePublicly();
        group.MapGet("/pages/{key}", async (string key, PublicPages pages, CancellationToken ct) =>
                await pages.GetAsync(key, ct) is { } page ? Results.Ok(page) : ApiProblems.NotFound("Page not found"))
            .CachePublicly();
    }

    public static void MapPages(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (PageAdmin pages, CancellationToken ct) => Results.Ok(await pages.ListAsync(ct)))
            .RequirePermission(Permissions.ContentWrite).NeverCache();
        group.MapPost(string.Empty, async (PageCreateInput? body, ClaimsPrincipal user, PageAdmin pages, CancellationToken ct) =>
                ToResult(await pages.CreateAsync(ActorId(user), body, ct)))
            .RequirePermission(Permissions.ContentWrite);
        group.MapGet("/{key}", async (string key, PageAdmin pages, CancellationToken ct) => ToResult(await pages.GetAsync(key, ct)))
            .RequirePermission(Permissions.ContentWrite).NeverCache();
        group.MapPut("/{key}", async (string key, PageDraftInput? body, ClaimsPrincipal user, PageAdmin pages, CancellationToken ct) =>
                ToResult(await pages.SaveDraftAsync(ActorId(user), key, body, ct)))
            .RequirePermission(Permissions.ContentWrite);
        group.MapDelete("/{key}", async (string key, ClaimsPrincipal user, PageAdmin pages, CancellationToken ct) =>
                ToResult(await pages.DeleteAsync(ActorId(user), key, ct)))
            .RequirePermission(Permissions.ContentWrite);
        group.MapPost("/{key}/publish", async (string key, ClaimsPrincipal user, PageAdmin pages, CancellationToken ct) =>
                ToResult(await pages.PublishAsync(ActorId(user), key, ct)))
            .RequirePermission(Permissions.ContentWrite);
        group.MapGet("/{key}/preview", async (string key, DateTimeOffset? at, PageAdmin pages, CancellationToken ct) =>
                ToResult(await pages.PreviewAsync(key, at?.ToUniversalTime(), ct)))
            .RequirePermission(Permissions.ContentWrite).NeverCache();
    }

    public static void MapNavigation(RouteGroupBuilder group)
    {
        group.MapGet(string.Empty, async (NavigationAdmin navigation, CancellationToken ct) => Results.Ok(await navigation.GetAsync(ct)))
            .RequirePermission(Permissions.ContentWrite).NeverCache();
        group.MapPut(string.Empty, async (NavigationInput? body, ClaimsPrincipal user, NavigationAdmin navigation, CancellationToken ct) =>
                ToResult(await navigation.SaveAsync(ActorId(user), body, ct)))
            .RequirePermission(Permissions.ContentWrite);
    }

    private static IResult ToResult<T>(ContentResult<T> result) => result.Outcome switch
    {
        ContentOutcome.Created => Results.Json(result.Value, statusCode: StatusCodes.Status201Created),
        ContentOutcome.Ok => Results.Ok(result.Value),
        ContentOutcome.NotFound => ApiProblems.NotFound("Page not found"),
        _ => ApiProblems.Validation(result.Errors!),
    };

    private static Guid ActorId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
