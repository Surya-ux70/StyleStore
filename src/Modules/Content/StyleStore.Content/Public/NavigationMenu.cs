using System.Text.Json;
using Dapper;
using Npgsql;
using StyleStore.Content.Domain;

namespace StyleStore.Content.Public;

/// <summary>
/// One entry in the menu drawer. <see cref="Type"/> is "category", "collection" or "link"; <see cref="Href"/> is where it
/// goes (categories and collections open the listing at /collections/[slug]). Only categories have children and images.
/// </summary>
public sealed record MenuItem(string Type, string? Slug, string Name, string Href, string? ImageKey, IReadOnlyList<MenuItem> Children);

/// <summary>One message of the rotating offer strip above the header.</summary>
public sealed record OfferItem(string Text, string? Href);

/// <summary>Response of GET /content/navigation.</summary>
public sealed record NavigationResult(IReadOnlyList<MenuItem> Menu, IReadOnlyList<OfferItem> Offers);

/// <summary>What the admin saves in the "navigation" page: an ordered menu (null: automatic) and the offer strip.</summary>
public sealed record NavigationDocument(MenuEntry[]? Menu, OfferItem[] Offers)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static readonly NavigationDocument Automatic = new(null, []);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static NavigationDocument FromJson(string? json)
    {
        try
        {
            var doc = string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<NavigationDocument>(json, Json);
            return doc is null ? Automatic : doc with { Offers = doc.Offers ?? [] };
        }
        catch (JsonException)
        {
            return Automatic;
        }
    }
}

/// <summary>A menu entry: a category (with what is below it), a collection, or a link with its own label.</summary>
public sealed record MenuEntry(string Type, Guid? Id, string? Label, string? Href);

/// <summary>
/// The menu and offer strip. Without a saved menu: the category tree (top level with images) followed by collections.
/// With one: its entries in order. Either way, categories and collections without active products are left out.
/// </summary>
public sealed class NavigationMenu(NpgsqlDataSource dataSource)
{
    public async Task<NavigationResult> GetAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var document = NavigationDocument.FromJson(await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT blocks::text FROM content.pages WHERE key = @key AND published_at IS NOT NULL", new { key = Page.Navigation }, cancellationToken: cancellationToken)));

        var categories = (await conn.QueryAsync<CategoryRow>(new CommandDefinition(
            """
            SELECT c.id AS Id, c.parent_id AS ParentId, c.slug AS Slug, c.name AS Name, c.image_key AS ImageKey,
                   EXISTS (SELECT 1 FROM catalog.product_categories pc
                             JOIN catalog.products p ON p.id = pc.product_id AND p.status = 'active'
                            WHERE pc.category_id = c.id) AS HasProducts
              FROM catalog.categories c
             ORDER BY c.sort_order, c.name
            """, cancellationToken: cancellationToken))).ToList();

        var collections = (await conn.QueryAsync<CollectionRow>(new CommandDefinition(
            """
            SELECT c.id AS Id, c.slug AS Slug, c.title AS Title
              FROM catalog.collections c
             WHERE EXISTS (SELECT 1 FROM catalog.collection_products cp
                             JOIN catalog.products p ON p.id = cp.product_id AND p.status = 'active'
                            WHERE cp.collection_id = c.id)
             ORDER BY c.title
            """, cancellationToken: cancellationToken))).ToList();

        var byParent = categories.ToLookup(c => c.ParentId);
        List<MenuItem> menu;
        if (document.Menu is null)
        {
            var roots = categories.Where(c => c.ParentId is null || categories.All(p => p.Id != c.ParentId));
            menu = [.. roots.Select(r => Build(r, byParent, depth: 0)).OfType<MenuItem>()];
            menu.AddRange(collections.Select(Collection));
        }
        else
        {
            var categoryById = categories.ToDictionary(c => c.Id);
            var collectionById = collections.ToDictionary(c => c.Id);
            menu = [.. document.Menu.Select(entry => entry.Type switch
            {
                "category" when entry.Id is { } id && categoryById.TryGetValue(id, out var category) => Build(category, byParent, depth: 0),
                "collection" when entry.Id is { } id && collectionById.TryGetValue(id, out var collection) => Collection(collection),
                "link" when entry.Label is not null && entry.Href is not null => new MenuItem("link", null, entry.Label, entry.Href, null, []),
                _ => null,
            }).OfType<MenuItem>()];
        }

        return new NavigationResult(menu, document.Offers);
    }

    private static MenuItem Collection(CollectionRow c) => new("collection", c.Slug, c.Title, $"/collections/{c.Slug}", null, []);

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
        public Guid Id { get; set; }

        public string Slug { get; set; } = "";

        public string Title { get; set; } = "";
    }
}
