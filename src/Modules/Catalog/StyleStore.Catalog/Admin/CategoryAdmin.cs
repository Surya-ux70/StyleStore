using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using StyleStore.Catalog.Domain;
using StyleStore.Catalog.Infrastructure;
using StyleStore.Persistence;

namespace StyleStore.Catalog.Admin;

public sealed record AdminCategory(
    Guid Id, Guid? ParentId, string Slug, string Name, string? ImageKey, int SortOrder, int ProductCount, IReadOnlyList<AdminCategory> Children);

/// <summary>POST creates (parentId puts it under another category); PUT replaces name, slug and image (moves go through the tree).</summary>
public sealed record CategoryInput(string? Name, string? Slug, Guid? ParentId, string? ImageKey);

public sealed record TreeNodeInput(Guid Id, Guid? ParentId);

/// <summary>The whole tree in display order: every category once, each with its parent (null at the top).</summary>
public sealed record CategoryTreeInput(TreeNodeInput[]? Nodes);

/// <summary>
/// Categories (build plan 7.5): a tree up to three levels deep, edited by drag and drop (PUT /admin/categories/tree saves
/// parents and order in one go). Category and collection slugs share the storefront's /collections/{slug} URLs, so a slug is
/// unique across both. Every change is audited and refreshes navigation, listings and rule collections.
/// </summary>
public sealed class CategoryAdmin(CommerceDbContext db, IOutbox outbox, IAuditLog audit)
{
    public const int MaxDepth = 3;
    public const int MaxNameLength = 80;

    public async Task<IReadOnlyList<AdminCategory>> TreeAsync(CancellationToken cancellationToken = default)
    {
        var rows = await db.Set<Category>().AsNoTracking()
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new
            {
                c.Id,
                c.ParentId,
                c.Slug,
                c.Name,
                c.ImageKey,
                c.SortOrder,
                Products = db.Set<ProductCategory>().Count(pc => pc.CategoryId == c.Id && pc.Product!.Status != ProductStatus.Archived),
            })
            .ToListAsync(cancellationToken);
        var byParent = rows.ToLookup(r => r.ParentId);

        // A cycle in bad data must not hang this: each category appears once.
        var seen = new HashSet<Guid>();
        List<AdminCategory> Build(Guid? parent) => [.. byParent[parent].Where(r => seen.Add(r.Id))
            .Select(r => new AdminCategory(r.Id, r.ParentId, r.Slug, r.Name, r.ImageKey, r.SortOrder, r.Products, Build(r.Id)))];

        return Build(null);
    }

    public async Task<AdminResult<AdminCategory>> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        Find(await TreeAsync(cancellationToken), id) is { } category ? AdminResult<AdminCategory>.Ok(category) : AdminResult<AdminCategory>.NotFound();

    public async Task<AdminResult<AdminCategory>> CreateAsync(Guid actorId, CategoryInput? input, CancellationToken cancellationToken = default)
    {
        var (name, slug, errors) = await CheckAsync(input, null, cancellationToken);
        if (input?.ParentId is { } parentId)
        {
            var depth = await DepthAsync(parentId, cancellationToken);
            if (depth is null)
            {
                errors["parentId"] = ["Unknown parent category."];
            }
            else if (depth >= MaxDepth)
            {
                errors["parentId"] = [$"Categories go at most {MaxDepth} levels deep."];
            }
        }

        if (errors.Count > 0)
        {
            return AdminResult<AdminCategory>.Invalid(errors);
        }

        var siblings = db.Set<Category>().Where(c => c.ParentId == input!.ParentId);
        var category = new Category
        {
            Id = Guid.CreateVersion7(),
            ParentId = input!.ParentId,
            Name = name,
            Slug = slug,
            ImageKey = input.ImageKey,
            SortOrder = await siblings.AnyAsync(cancellationToken) ? await siblings.MaxAsync(c => c.SortOrder, cancellationToken) + 1 : 0,
        };
        db.Add(category);
        audit.Record(ProductAdmin.Actor(actorId), "category.created", "category", category.Id.ToString(), after: new { name, slug, category.ParentId, category.ImageKey });
        outbox.Enqueue(CatalogStructureChangedHandler.Type, new { what = "category" });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<AdminCategory>.Created((await GetAsync(category.Id, cancellationToken)).Value!);
    }

    public async Task<AdminResult<AdminCategory>> UpdateAsync(Guid actorId, Guid id, CategoryInput? input, CancellationToken cancellationToken = default)
    {
        var category = await db.Set<Category>().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (category is null)
        {
            return AdminResult<AdminCategory>.NotFound();
        }

        var (name, slug, errors) = await CheckAsync(input, id, cancellationToken);
        if (input?.ParentId is { } parent && parent != category.ParentId)
        {
            errors["parentId"] = ["Move categories with PUT /admin/categories/tree."];
        }

        if (errors.Count > 0)
        {
            return AdminResult<AdminCategory>.Invalid(errors);
        }

        var before = new { category.Name, category.Slug, category.ImageKey };
        category.Name = name;
        category.Slug = slug;
        category.ImageKey = input!.ImageKey;
        audit.Record(ProductAdmin.Actor(actorId), "category.updated", "category", id.ToString(), before, new { category.Name, category.Slug, category.ImageKey });
        outbox.Enqueue(CatalogStructureChangedHandler.Type, new { what = "category" });
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<AdminResult<bool>> DeleteAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default)
    {
        var category = await db.Set<Category>().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (category is null)
        {
            return AdminResult<bool>.NotFound();
        }

        if (await db.Set<Category>().AnyAsync(c => c.ParentId == id, cancellationToken))
        {
            return AdminResult<bool>.Invalid("category", "Move or delete the categories inside it first.");
        }

        var products = await db.Set<ProductCategory>().CountAsync(pc => pc.CategoryId == id, cancellationToken);
        if (products > 0)
        {
            return AdminResult<bool>.Invalid("category", $"{products} products are in this category. Move them to another category first.");
        }

        var rules = await db.Set<Collection>().AsNoTracking().Where(c => !c.IsManual && c.RulesJson != null).Select(c => new { c.Title, c.RulesJson }).ToListAsync(cancellationToken);
        if (rules.FirstOrDefault(c => CollectionRuleSet.FromJson(c.RulesJson)?.CategoryIds.Contains(id) == true) is { } usedBy)
        {
            return AdminResult<bool>.Invalid("category", $"The collection \"{usedBy.Title}\" uses this category in its rules. Change the collection first.");
        }

        if (await ContentReferences.PagesUsingAsync(db, id, cancellationToken) is { Count: > 0 } pages)
        {
            return AdminResult<bool>.Invalid("category", $"Used on {ContentReferences.Describe(pages)}. Remove it there first.");
        }

        db.Remove(category);
        audit.Record(ProductAdmin.Actor(actorId), "category.deleted", "category", id.ToString(), new { category.Name, category.Slug, category.ParentId });
        outbox.Enqueue(CatalogStructureChangedHandler.Type, new { what = "category" });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<bool>.Ok(true);
    }

    /// <summary>Saves the whole tree at once (drag and drop): parents and order among siblings, as listed.</summary>
    public async Task<AdminResult<IReadOnlyList<AdminCategory>>> SaveTreeAsync(Guid actorId, CategoryTreeInput? input, CancellationToken cancellationToken = default)
    {
        var nodes = input?.Nodes ?? [];
        var categories = await db.Set<Category>().ToDictionaryAsync(c => c.Id, cancellationToken);
        if (nodes.Length != categories.Count || nodes.Select(n => n.Id).Distinct().Count() != nodes.Length || nodes.Any(n => !categories.ContainsKey(n.Id)))
        {
            return AdminResult<IReadOnlyList<AdminCategory>>.Invalid("nodes", "Send every category exactly once (someone else may have added or removed one; reload and try again).");
        }

        var parentOf = nodes.ToDictionary(n => n.Id, n => n.ParentId);
        foreach (var node in nodes)
        {
            if (node.ParentId is { } parent && !parentOf.ContainsKey(parent))
            {
                return AdminResult<IReadOnlyList<AdminCategory>>.Invalid("nodes", "A parent is not one of the categories.");
            }

            var depth = 1;
            for (var at = node.ParentId; at is { } current; at = parentOf[current])
            {
                if (current == node.Id || ++depth > MaxDepth)
                {
                    return AdminResult<IReadOnlyList<AdminCategory>>.Invalid("nodes", current == node.Id
                        ? $"\"{categories[node.Id].Name}\" cannot be inside itself."
                        : $"Categories go at most {MaxDepth} levels deep (\"{categories[node.Id].Name}\" would be deeper).");
                }
            }
        }

        var before = categories.Values.OrderBy(c => c.SortOrder).Select(c => new { c.Id, c.ParentId, c.SortOrder }).ToArray();
        foreach (var group in nodes.GroupBy(n => n.ParentId))
        {
            var position = 0;
            foreach (var node in group)
            {
                categories[node.Id].ParentId = node.ParentId;
                categories[node.Id].SortOrder = position++;
            }
        }

        audit.Record(ProductAdmin.Actor(actorId), "category.tree_saved", "category", null, new { nodes = before },
            new { nodes = categories.Values.OrderBy(c => c.SortOrder).Select(c => new { c.Id, c.ParentId, c.SortOrder }).ToArray() });
        outbox.Enqueue(CatalogStructureChangedHandler.Type, new { what = "category" });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<IReadOnlyList<AdminCategory>>.Ok(await TreeAsync(cancellationToken));
    }

    private async Task<(string Name, string Slug, Dictionary<string, string[]> Errors)> CheckAsync(CategoryInput? input, Guid? id, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var name = input?.Name?.Trim() ?? "";
        if (name.Length is 0 or > MaxNameLength)
        {
            errors["name"] = [$"A name of 1 to {MaxNameLength} characters."];
        }

        var slug = string.IsNullOrWhiteSpace(input?.Slug) ? Slugs.From(name) : input.Slug.Trim();
        if (!Slugs.IsValid(slug))
        {
            errors["slug"] = ["Lower-case letters, digits and single hyphens, e.g. \"linen-shirts\"."];
        }
        else if (await CatalogSlugs.TakenAsync(db, slug, id, cancellationToken) is { } owner)
        {
            errors["slug"] = [$"\"{slug}\" is already used by {owner}."];
        }

        if (input?.ImageKey is { } key && !await MediaKeys.ExistsAsync(db, key, cancellationToken))
        {
            errors["imageKey"] = ["Pick a processed photo from the media library."];
        }

        return (name, slug, errors);
    }

    private async Task<int?> DepthAsync(Guid id, CancellationToken cancellationToken)
    {
        var parents = await db.Set<Category>().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.ParentId, cancellationToken);
        if (!parents.ContainsKey(id))
        {
            return null;
        }

        var depth = 0;
        for (Guid? at = id; at is { } current && parents.ContainsKey(current) && depth <= MaxDepth; at = parents[current])
        {
            depth++;
        }

        return depth;
    }

    private static AdminCategory? Find(IEnumerable<AdminCategory> nodes, Guid id)
    {
        foreach (var node in nodes)
        {
            if (node.Id == id)
            {
                return node;
            }

            if (Find(node.Children, id) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}

/// <summary>Slugs shared by categories and collections (both live at /collections/{slug} in the store).</summary>
public static class CatalogSlugs
{
    /// <summary>What already uses the slug ("the category \"Shirts\""), ignoring <paramref name="exceptId"/>; null when free.</summary>
    public static async Task<string?> TakenAsync(CommerceDbContext db, string slug, Guid? exceptId, CancellationToken cancellationToken)
    {
        var category = await db.Set<Category>().AsNoTracking().Where(c => c.Slug == slug && c.Id != exceptId).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken);
        if (category is not null)
        {
            return $"the category \"{category}\"";
        }

        var collection = await db.Set<Collection>().AsNoTracking().Where(c => c.Slug == slug && c.Id != exceptId).Select(c => c.Title).FirstOrDefaultAsync(cancellationToken);
        return collection is null ? null : $"the collection \"{collection}\"";
    }
}

/// <summary>Where content (pages and the navigation menu) refers to catalog things, so they are not deleted from under it.</summary>
public static class ContentReferences
{
    /// <summary>Keys of content pages (published or draft, including "navigation") that mention the id.</summary>
    public static async Task<IReadOnlyList<string>> PagesUsingAsync(CommerceDbContext db, Guid id, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        return [.. await db.Database.GetDbConnection().QueryAsync<string>(new CommandDefinition(
            "SELECT key FROM content.pages WHERE strpos(blocks::text, @id) > 0 OR strpos(draft_blocks::text, @id) > 0 ORDER BY key",
            new { id = id.ToString() }, db.Database.CurrentTransaction?.GetDbTransaction(), cancellationToken: cancellationToken))];
    }

    /// <summary>"the navigation menu" / "the pages home, diwali-sale".</summary>
    public static string Describe(IReadOnlyList<string> keys)
    {
        var pages = keys.Where(k => k != "navigation").ToList();
        var parts = new List<string>();
        if (keys.Contains("navigation"))
        {
            parts.Add("the navigation menu");
        }

        if (pages.Count > 0)
        {
            parts.Add($"the page{(pages.Count > 1 ? "s" : "")} {string.Join(", ", pages)}");
        }

        return string.Join(" and ", parts);
    }
}

/// <summary>Keys of processed photos (any size and format in media.variant_keys).</summary>
public static class MediaKeys
{
    public static async Task<bool> ExistsAsync(CommerceDbContext db, string key, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        return await db.Database.GetDbConnection().ExecuteScalarAsync<bool>(new CommandDefinition(
            """
            SELECT EXISTS (SELECT 1 FROM catalog.media m, jsonb_each(m.variant_keys) s(size, formats), jsonb_each_text(s.formats) f(format, key)
                            WHERE m.status = 'ready' AND f.key = @key)
            """, new { key }, db.Database.CurrentTransaction?.GetDbTransaction(), cancellationToken: cancellationToken));
    }
}
