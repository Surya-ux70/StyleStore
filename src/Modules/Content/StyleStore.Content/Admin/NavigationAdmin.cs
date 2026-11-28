using Dapper;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Content.Domain;
using StyleStore.Content.Infrastructure;
using StyleStore.Content.Public;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Content.Admin;

/// <summary>menu null keeps the automatic menu (category tree, then collections); offers are the rotating strip.</summary>
public sealed record NavigationInput(MenuEntry[]? Menu, OfferItem[]? Offers);

public sealed record AdminNavigation(MenuEntry[]? Menu, OfferItem[] Offers, DateTimeOffset? PublishedAt);

/// <summary>
/// GET/PUT /admin/navigation: the menu drawer's entries and the offer strip, stored in the "navigation" page and live as soon
/// as they are saved (the store revalidates every page, since the header is on all of them).
/// </summary>
public sealed class NavigationAdmin(CommerceDbContext db, NpgsqlDataSource dataSource, IOutbox outbox, IAuditLog audit, IClock clock)
{
    public const int MaxMenuEntries = 20;
    public const int MaxOffers = 5;

    public async Task<AdminNavigation> GetAsync(CancellationToken cancellationToken = default)
    {
        var page = await db.Set<Page>().AsNoTracking().FirstOrDefaultAsync(p => p.Key == Page.Navigation, cancellationToken);
        var doc = page?.PublishedAt is null ? NavigationDocument.Automatic : NavigationDocument.FromJson(page.BlocksJson);
        return new AdminNavigation(doc.Menu, doc.Offers, page?.PublishedAt);
    }

    public async Task<ContentResult<AdminNavigation>> SaveAsync(Guid actorId, NavigationInput? input, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>();
        var menu = input?.Menu is null ? null : await CheckMenuAsync(input.Menu, errors, cancellationToken);
        var offers = CheckOffers(input?.Offers ?? [], errors);
        if (errors.Count > 0)
        {
            return ContentResult<AdminNavigation>.Invalid(errors);
        }

        var page = await db.Set<Page>().FirstOrDefaultAsync(p => p.Key == Page.Navigation, cancellationToken);
        if (page is null)
        {
            page = new Page { Key = Page.Navigation, Title = "Navigation", DraftBlocksJson = "{}" };
            db.Add(page);
        }

        var before = page.PublishedAt is null ? null : page.BlocksJson;
        var now = clock.UtcNow;
        page.BlocksJson = new NavigationDocument(menu, offers).ToJson();
        page.DraftBlocksJson = page.BlocksJson;
        page.PublishedAt = now;
        page.UpdatedAt = now;
        audit.Record(PageAdmin.Actor(actorId), "navigation.saved", "page", Page.Navigation, new { navigation = before }, new { navigation = page.BlocksJson });
        outbox.Enqueue(ContentChangedHandler.Type, new { tags = ContentChangedHandler.TagsFor(Page.Navigation) });
        await db.SaveChangesAsync(cancellationToken);
        return ContentResult<AdminNavigation>.Ok(await GetAsync(cancellationToken));
    }

    private async Task<MenuEntry[]?> CheckMenuAsync(MenuEntry[] entries, Dictionary<string, string[]> errors, CancellationToken cancellationToken)
    {
        if (entries.Length > MaxMenuEntries)
        {
            errors["menu"] = [$"At most {MaxMenuEntries} menu entries."];
            return null;
        }

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var ids = entries.Where(e => e.Id is not null).Select(e => e.Id!.Value).Distinct().ToArray();
        var categories = (await conn.QueryAsync<Guid>(new CommandDefinition("SELECT id FROM catalog.categories WHERE id = ANY(@ids)", new { ids }, cancellationToken: cancellationToken))).ToHashSet();
        var collections = (await conn.QueryAsync<Guid>(new CommandDefinition("SELECT id FROM catalog.collections WHERE id = ANY(@ids)", new { ids }, cancellationToken: cancellationToken))).ToHashSet();

        var tidy = new List<MenuEntry>();
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            var at = $"menu[{i}]";
            switch (entry?.Type)
            {
                case "category" or "collection":
                    var known = entry.Type == "category" ? categories : collections;
                    if (entry.Id is not { } id || !known.Contains(id))
                    {
                        errors[$"{at}.id"] = [$"Unknown {entry.Type}."];
                    }
                    else if (tidy.Any(t => t.Id == id))
                    {
                        errors[$"{at}.id"] = ["Already in the menu."];
                    }
                    else
                    {
                        tidy.Add(new MenuEntry(entry.Type, id, null, null));
                    }

                    break;
                case "link":
                    var label = entry.Label?.Trim() ?? "";
                    if (label.Length is 0 or > 40)
                    {
                        errors[$"{at}.label"] = ["A label of 1 to 40 characters."];
                    }

                    if (!PageBlocks.IsValidHref(entry.Href?.Trim()))
                    {
                        errors[$"{at}.href"] = ["A store path starting with / (e.g. /track) or an https:// link."];
                    }

                    tidy.Add(new MenuEntry("link", null, label, entry.Href?.Trim()));
                    break;
                default:
                    errors[$"{at}.type"] = ["The type is category, collection or link."];
                    break;
            }
        }

        return [.. tidy];
    }

    private static OfferItem[] CheckOffers(OfferItem[] offers, Dictionary<string, string[]> errors)
    {
        if (offers.Length > MaxOffers)
        {
            errors["offers"] = [$"At most {MaxOffers} offers."];
            return [];
        }

        var tidy = new List<OfferItem>();
        for (var i = 0; i < offers.Length; i++)
        {
            var text = offers[i]?.Text?.Trim() ?? "";
            var href = string.IsNullOrWhiteSpace(offers[i]?.Href) ? null : offers[i].Href!.Trim();
            if (text.Length is 0 or > 100)
            {
                errors[$"offers[{i}].text"] = ["1 to 100 characters, e.g. \"Free shipping above ₹999\"."];
            }

            if (href is not null && !PageBlocks.IsValidHref(href))
            {
                errors[$"offers[{i}].href"] = ["A store path starting with / or an https:// link."];
            }

            tidy.Add(new OfferItem(text, href));
        }

        return [.. tidy];
    }
}
