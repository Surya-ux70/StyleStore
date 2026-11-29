using Dapper;
using Npgsql;

namespace StyleStore.Catalog.Queries;

/// <summary>A link to another listing: its slug, title and store path.</summary>
public sealed record ListingLink(string Slug, string Title, string Href);

/// <summary>
/// Response of GET /catalog/listings/{slug}: what the listing page at /collections/[slug] shows above the grid.
/// <see cref="Kind"/> is "category" or "collection". <see cref="Breadcrumb"/> holds a category's parents, top level first
/// (empty for top-level categories and for collections); <see cref="Children"/> its subcategories that have active
/// products (shown as chips). <see cref="ImageKey"/> is the category's image, if any.
/// </summary>
public sealed record ListingInfoResult(
    string Kind, string Slug, string Title, string? ImageKey, IReadOnlyList<ListingLink> Breadcrumb, IReadOnlyList<ListingLink> Children);

/// <summary>
/// Looks up a listing slug. Categories and collections share one set of slugs (the admin refuses duplicates); if old data
/// has both, the category wins, matching what /catalog/products?category= would show.
/// </summary>
public sealed class ListingInfo(NpgsqlDataSource dataSource)
{
    public static string Href(string slug) => $"/collections/{slug}";

    public async Task<ListingInfoResult?> GetAsync(string slug, CancellationToken cancellationToken = default)
    {
        var key = slug.Trim().ToLowerInvariant();
        if (key.Length is 0 or > 80)
        {
            return null;
        }

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var found = await conn.QueryFirstOrDefaultAsync<Row>(new CommandDefinition(
            """
            SELECT * FROM (
                SELECT 'category' AS Kind, id AS Id, slug AS Slug, name AS Title, image_key AS ImageKey, parent_id AS ParentId, 0 AS Rank
                  FROM catalog.categories WHERE slug = @key
                UNION ALL
                SELECT 'collection', id, slug, title, NULL, NULL, 1
                  FROM catalog.collections WHERE slug = @key
            ) found
            ORDER BY Rank
            LIMIT 1
            """, new { key }, cancellationToken: cancellationToken));
        if (found is null)
        {
            return null;
        }

        if (found.Kind == "collection")
        {
            return new ListingInfoResult(found.Kind, found.Slug, found.Title, null, [], []);
        }

        // Parents, nearest first; UNION (not UNION ALL) and the depth guard stop a cycle in bad data from looping.
        var parents = found.ParentId is not { } parentId ? [] : (await conn.QueryAsync<(string Slug, string Name)>(new CommandDefinition(
            """
            WITH RECURSIVE up AS (
                SELECT id, parent_id, slug, name, 0 AS depth FROM catalog.categories WHERE id = @parentId
                UNION
                SELECT c.id, c.parent_id, c.slug, c.name, up.depth + 1
                  FROM catalog.categories c JOIN up ON c.id = up.parent_id
                 WHERE up.depth < 5
            )
            SELECT slug, name FROM up ORDER BY depth DESC
            """, new { parentId }, cancellationToken: cancellationToken))).ToList();

        // Subcategories with an active product in them or anywhere below them (the same rule as the menu).
        var children = (await conn.QueryAsync<(string Slug, string Name)>(new CommandDefinition(
            """
            SELECT c.slug, c.name
              FROM catalog.categories c
             WHERE c.parent_id = @id
               AND EXISTS (
                    WITH RECURSIVE down AS (
                        SELECT c.id AS id
                        UNION
                        SELECT k.id FROM catalog.categories k JOIN down ON k.parent_id = down.id
                    )
                    SELECT 1 FROM catalog.product_categories pc
                      JOIN catalog.products p ON p.id = pc.product_id AND p.status = 'active'
                      JOIN down ON down.id = pc.category_id)
             ORDER BY c.sort_order, c.name
            """, new { id = found.Id }, cancellationToken: cancellationToken))).ToList();

        return new ListingInfoResult(
            found.Kind,
            found.Slug,
            found.Title,
            found.ImageKey,
            [.. parents.Select(p => new ListingLink(p.Slug, p.Name, Href(p.Slug)))],
            [.. children.Select(c => new ListingLink(c.Slug, c.Name, Href(c.Slug)))]);
    }

    private sealed class Row
    {
        public string Kind { get; set; } = "";

        public Guid Id { get; set; }

        public string Slug { get; set; } = "";

        public string Title { get; set; } = "";

        public string? ImageKey { get; set; }

        public Guid? ParentId { get; set; }

        public int Rank { get; set; }
    }
}
