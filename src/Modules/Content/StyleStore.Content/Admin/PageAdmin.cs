using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using StyleStore.Content.Domain;
using StyleStore.Content.Infrastructure;
using StyleStore.Content.Public;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Content.Admin;

public enum ContentOutcome
{
    Ok,
    Created,
    NotFound,
    Invalid,
}

public sealed record ContentResult<T>(ContentOutcome Outcome, T? Value = default, Dictionary<string, string[]>? Errors = null)
{
    public static ContentResult<T> Ok(T value) => new(ContentOutcome.Ok, value);

    public static ContentResult<T> NotFound() => new(ContentOutcome.NotFound);

    public static ContentResult<T> Invalid(Dictionary<string, string[]> errors) => new(ContentOutcome.Invalid, Errors: errors);

    public static ContentResult<T> Invalid(string field, string message) => new(ContentOutcome.Invalid, Errors: new() { [field] = [message] });
}

public sealed record AdminPageRow(string Key, string Title, DateTimeOffset? PublishedAt, DateTimeOffset UpdatedAt, bool HasUnpublishedChanges, int BlockCount);

public sealed record AdminPage(
    string Key, string Title, JsonElement DraftBlocks, JsonElement PublishedBlocks, DateTimeOffset? PublishedAt, DateTimeOffset UpdatedAt, bool HasUnpublishedChanges);

public sealed record PageCreateInput(string? Key, string? Title);

/// <summary>PUT saves the draft: the title and the whole list of blocks in order.</summary>
public sealed record PageDraftInput(string? Title, JsonElement? Blocks);

/// <summary>
/// The homepage and campaign page builder (build plan 7.5): edit a draft, preview it at any moment of its schedule, publish
/// it (which revalidates the store), and the worker refreshes the page when a scheduled block starts or ends.
/// </summary>
public sealed partial class PageAdmin(CommerceDbContext db, PageBlocks blocks, IOutbox outbox, IAuditLog audit, IClock clock)
{
    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex KeyPattern();

    public static bool IsValidKey(string? key) => key is { Length: > 0 and <= 60 } && KeyPattern().IsMatch(key) && key != Page.Navigation;

    public async Task<IReadOnlyList<AdminPageRow>> ListAsync(CancellationToken cancellationToken = default)
    {
        var pages = await db.Set<Page>().AsNoTracking().Where(p => p.Key != Page.Navigation).OrderBy(p => p.Key != Page.Home).ThenBy(p => p.Key).ToListAsync(cancellationToken);
        return [.. pages.Select(p => new AdminPageRow(p.Key, p.Title, p.PublishedAt, p.UpdatedAt, Unpublished(p), PageBlocks.Parse(p.DraftBlocksJson).Count))];
    }

    public async Task<ContentResult<AdminPage>> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        var page = IsValidKey(key) ? await db.Set<Page>().AsNoTracking().FirstOrDefaultAsync(p => p.Key == key, cancellationToken) : null;
        return page is null ? ContentResult<AdminPage>.NotFound() : ContentResult<AdminPage>.Ok(View(page));
    }

    public async Task<ContentResult<AdminPage>> CreateAsync(Guid actorId, PageCreateInput? input, CancellationToken cancellationToken = default)
    {
        var key = input?.Key?.Trim() ?? "";
        var title = input?.Title?.Trim() ?? "";
        var errors = new Dictionary<string, string[]>();
        if (!IsValidKey(key))
        {
            errors["key"] = ["Lower-case letters, digits and single hyphens, e.g. \"diwali-sale\" (not \"navigation\")."];
        }
        else if (await db.Set<Page>().AnyAsync(p => p.Key == key, cancellationToken))
        {
            errors["key"] = [$"A page \"{key}\" already exists."];
        }

        CheckTitle(title, errors);
        if (errors.Count > 0)
        {
            return ContentResult<AdminPage>.Invalid(errors);
        }

        var page = new Page { Key = key, Title = title, BlocksJson = "[]", DraftBlocksJson = "[]", UpdatedAt = clock.UtcNow };
        db.Add(page);
        audit.Record(Actor(actorId), "page.created", "page", key, after: new { title });
        await db.SaveChangesAsync(cancellationToken);
        return new ContentResult<AdminPage>(ContentOutcome.Created, View(page));
    }

    public async Task<ContentResult<AdminPage>> SaveDraftAsync(Guid actorId, string key, PageDraftInput? input, CancellationToken cancellationToken = default)
    {
        var page = IsValidKey(key) ? await db.Set<Page>().FirstOrDefaultAsync(p => p.Key == key, cancellationToken) : null;
        if (page is null)
        {
            return ContentResult<AdminPage>.NotFound();
        }

        var errors = new Dictionary<string, string[]>();
        var title = input?.Title?.Trim() ?? "";
        CheckTitle(title, errors);
        var checkedBlocks = await blocks.CheckAsync(input?.Blocks, errors, cancellationToken);
        if (checkedBlocks is null || errors.Count > 0)
        {
            return ContentResult<AdminPage>.Invalid(errors);
        }

        var before = new { page.Title, blocks = page.DraftBlocksJson };
        page.Title = title;
        page.DraftBlocksJson = PageBlocks.Serialize(checkedBlocks);
        page.UpdatedAt = clock.UtcNow;
        audit.Record(Actor(actorId), "page.draft_saved", "page", key, before, new { title, blocks = page.DraftBlocksJson });
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(key, cancellationToken);
    }

    /// <summary>Publishes the draft after checking it again (a photo, category or collection may have gone since it was saved).</summary>
    public async Task<ContentResult<AdminPage>> PublishAsync(Guid actorId, string key, CancellationToken cancellationToken = default)
    {
        var page = IsValidKey(key) ? await db.Set<Page>().FirstOrDefaultAsync(p => p.Key == key, cancellationToken) : null;
        if (page is null)
        {
            return ContentResult<AdminPage>.NotFound();
        }

        var errors = new Dictionary<string, string[]>();
        var draft = await blocks.CheckAsync(JsonDocument.Parse(page.DraftBlocksJson).RootElement.Clone(), errors, cancellationToken);
        if (draft is null)
        {
            return ContentResult<AdminPage>.Invalid(errors);
        }

        var now = clock.UtcNow;
        var before = new { blocks = page.BlocksJson, page.PublishedAt };
        page.BlocksJson = PageBlocks.Serialize(draft);
        page.DraftBlocksJson = page.BlocksJson;
        page.PublishedAt = now;
        page.NextChangeAt = PageBlocks.NextChange(draft, now);
        audit.Record(Actor(actorId), "page.published", "page", key, before, new { blocks = page.BlocksJson, publishedAt = now });
        outbox.Enqueue(ContentChangedHandler.Type, new { tags = ContentChangedHandler.TagsFor(key) });
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(key, cancellationToken);
    }

    public async Task<ContentResult<bool>> DeleteAsync(Guid actorId, string key, CancellationToken cancellationToken = default)
    {
        var page = IsValidKey(key) ? await db.Set<Page>().FirstOrDefaultAsync(p => p.Key == key, cancellationToken) : null;
        if (page is null)
        {
            return ContentResult<bool>.NotFound();
        }

        if (key == Page.Home)
        {
            return ContentResult<bool>.Invalid("key", "The home page cannot be deleted.");
        }

        db.Remove(page);
        audit.Record(Actor(actorId), "page.deleted", "page", key, new { page.Title, blocks = page.BlocksJson, draft = page.DraftBlocksJson, page.PublishedAt });
        if (page.PublishedAt is not null)
        {
            outbox.Enqueue(ContentChangedHandler.Type, new { tags = ContentChangedHandler.TagsFor(key) });
        }

        await db.SaveChangesAsync(cancellationToken);
        return ContentResult<bool>.Ok(true);
    }

    /// <summary>The draft exactly as the store would show it at <paramref name="at"/> (now by default).</summary>
    public async Task<ContentResult<PageResult>> PreviewAsync(string key, DateTimeOffset? at, CancellationToken cancellationToken = default)
    {
        var page = IsValidKey(key) ? await db.Set<Page>().AsNoTracking().FirstOrDefaultAsync(p => p.Key == key, cancellationToken) : null;
        return page is null
            ? ContentResult<PageResult>.NotFound()
            : ContentResult<PageResult>.Ok(new PageResult(page.Key, page.Title, await blocks.ResolveAsync(PageBlocks.Parse(page.DraftBlocksJson), at ?? clock.UtcNow, cancellationToken)));
    }

    internal static string Actor(Guid actorId) => $"admin:{actorId}";

    private static void CheckTitle(string title, Dictionary<string, string[]> errors)
    {
        if (title.Length is 0 or > 120)
        {
            errors["title"] = ["A title of 1 to 120 characters."];
        }
    }

    private static bool Unpublished(Page page) => page.PublishedAt is null || page.DraftBlocksJson != page.BlocksJson;

    private static AdminPage View(Page page) => new(
        page.Key, page.Title, JsonDocument.Parse(page.DraftBlocksJson).RootElement.Clone(), JsonDocument.Parse(page.BlocksJson).RootElement.Clone(),
        page.PublishedAt, page.UpdatedAt, Unpublished(page));
}
