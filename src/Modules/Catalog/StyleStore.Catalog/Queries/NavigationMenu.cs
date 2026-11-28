using Dapper;
using Npgsql;

namespace StyleStore.Catalog.Queries;

/// <summary>
/// One entry in the menu drawer. <see cref="Type"/> is "category" or "collection"; <see cref="Href"/> is the
/// storefront path (both open the listing page at /collections/[slug]). Only categories have children and images.
/// </summary>
public sealed record MenuItem(string Type, string Slug, string Name, string Href, string? ImageKey, IReadOnlyList<MenuItem> Children);

/// <summary>Response of GET /content/navigation. Offers (the rotating strip above the header) arrive with the CMS, so it is empty for now.</summary>
public sealed record NavigationResult(IReadOnlyList<MenuItem> Menu, IReadOnlyList<string> Offers);

/// <summary>The menu: the category tree (top level with images) followed by collections. Empty categories and collections are left out.</summary>
public sealed class NavigationMenu(NpgsqlDataSource dataSource)
{
    public async Task<NavigationResult> GetAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);

        var categories = (await conn.QueryAsync<CategoryRow>(new CommandDefinition(
            """
            SELECT c.id AS Id, c.parent_id AS ParentId, c.slug AS Slug, c.name AS Name, c.image_key AS ImageKey,
                   EXISTS (SELECT 1 FROM catalog.product_categories pc
                             JOIN catalog.products p ON p.id = pc.product_id AND p.status = 'active'
                            WHERE pc.category_id = c.id) AS HasProducts
              FROM catalog.categories c
             ORDER BY c.sort_order, c.name
            """, cancellationToken: cancellationToken))).ToList();

        var collections = await conn.QueryAsync<CollectionRow>(new CommandDefinition(
            """
            SELECT c.slug AS Slug, c.title AS Title
              FROM catalog.collections c
             WHERE EXISTS (SELECT 1 FROM catalog.collection_products cp
                             JOIN catalog.products p ON p.id = cp.product_id AND p.status = 'active'
                            WHERE cp.collection_id = c.id)
             ORDER BY c.title
            """, cancellationToken: cancellationToken));

        var byParent = categories.ToLookup(c => c.ParentId);
        var roots = categories.Where(c => c.ParentId is null || categories.All(p => p.Id != c.ParentId));

        var menu = roots.Select(r => Build(r, byParent, depth: 0)).OfType<MenuItem>().ToList();
        menu.AddRange(collections.Select(c => new MenuItem("collection", c.Slug, c.Title, $"/collections/{c.Slug}", null, [])));
        return new NavigationResult(menu, []);
    }

    /// <summary>Builds a category with its children; returns null when neither it nor anything below it has products.</summary>
    private static MenuItem? Build(CategoryRow row, ILookup<Guid?, CategoryRow> byParent, int depth)
    {
        // Depth guard: a cycle in bad data must not hang the menu.
        var children = depth >= 5
            ? []
            : byParent[row.Id].Select(c => Build(c, byParent, depth + 1)).OfType<MenuItem>().ToList();
        return row.HasProducts || children.Count > 0
            ? new MenuItem("category", row.Slug, row.Name, $"/collections/{row.Slug}", row.ImageKey, children)
            : null;
    }

    private sealed class CategoryRow
    {
        public Guid Id { get; set; }

        public Guid? ParentId { get; set; }

        public string Slug { get; set; } = "";

        public string Name { get; set; } = "";

        public string? ImageKey { get; set; }

        public bool HasProducts { get; set; }
    }

    private sealed class CollectionRow
    {
        public string Slug { get; set; } = "";

        public string Title { get; set; } = "";
    }
}
