using System.Globalization;
using System.Text.Json;
using Dapper;
using Npgsql;
using StyleStore.Catalog.Infrastructure;

namespace StyleStore.Catalog.Queries;

/// <summary>
/// The public listing and its facet counts (LLD section 16). One rule drives both: a shopper's filters pick
/// "matching variants" (active, in stock, and matching size, colour and price together), and a product shows
/// up when it has at least one. Product-level filters (category, collection, search, fit) apply to the
/// product itself. Facet counts reuse the same rules with that facet's own selection removed.
/// In-stock comes from catalog.variant_facets, which the FacetProjector keeps current.
/// </summary>
public sealed class ProductListing(NpgsqlDataSource dataSource, ProductSearch search)
{
    private const int MaxSearchResults = 500;

    private static readonly Dictionary<ListingSort, SortSpec> Sorts = new()
    {
        [ListingSort.Newest] = new("coalesce(p.published_at, p.created_at)", Desc: true, IsTime: true),
        [ListingSort.PriceAsc] = new("m.price_minor", Desc: false, IsTime: false),
        [ListingSort.PriceDesc] = new("m.price_minor", Desc: true, IsTime: false),
        [ListingSort.Popular] = new("p.sales_count::bigint", Desc: true, IsTime: false),
        [ListingSort.Relevance] = new("array_position(@searchIds, p.id)::bigint", Desc: false, IsTime: false),
    };

    /// <summary>Returns null when the cursor's key cannot be read (the caller answers 400).</summary>
    public async Task<ProductPage?> ListAsync(ListingRequest request, CancellationToken cancellationToken = default)
    {
        var spec = Sorts[request.Sort];
        var parameters = new DynamicParameters();
        var searchIds = await SearchIdsAsync(request.Filters, cancellationToken);
        var parts = Parts.Build(request.Filters, searchIds, exclude: null, parameters);

        var cursorSql = "";
        if (request.Cursor is { } cursor)
        {
            if (!TryReadKey(cursor.Key, spec, out var key))
            {
                return null;
            }

            parameters.Add("cursorKey", key);
            parameters.Add("cursorId", cursor.Id);
            cursorSql = $" AND ({spec.Expression}, p.id) {(spec.Desc ? "<" : ">")} (@cursorKey, @cursorId)";
        }

        var direction = spec.Desc ? "DESC" : "ASC";
        parameters.Add("take", request.Limit + 1);

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);

        var rows = (await conn.QueryAsync<Row>(new CommandDefinition(
            $"""
            {parts.MatchedCte}
            SELECT p.id AS Id, p.slug AS Slug, p.title AS Title, m.price_minor AS PriceMinor, m.compare_at_minor AS CompareAtMinor,
                   {(spec.IsTime ? $"{spec.Expression} AS SortTime, NULL::bigint AS SortNumber" : $"NULL::timestamptz AS SortTime, {spec.Expression} AS SortNumber")}
              FROM catalog.products p
              JOIN matched m ON m.product_id = p.id
             WHERE {parts.ProductWhere}{cursorSql}
             ORDER BY {spec.Expression} {direction}, p.id {direction}
             LIMIT @take
            """, parameters, cancellationToken: cancellationToken))).ToList();

        var total = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            $"""
            {parts.MatchedCte}
            SELECT count(*) FROM catalog.products p JOIN matched m ON m.product_id = p.id WHERE {parts.ProductWhere}
            """, parameters, cancellationToken: cancellationToken));

        var hasMore = rows.Count > request.Limit;
        var page = rows.Take(request.Limit).ToList();
        var cards = await BuildCardsAsync(conn, page, cancellationToken);
        var next = hasMore
            ? new ListingCursor(request.Sort, spec.IsTime
                ? page[^1].SortTime!.Value.ToString("O", CultureInfo.InvariantCulture)
                : page[^1].SortNumber!.Value.ToString(CultureInfo.InvariantCulture), page[^1].Id).Encode()
            : null;

        return new ProductPage(cards, next, total);
    }

    public async Task<FacetResult> FacetsAsync(ListingFilters filters, CancellationToken cancellationToken = default)
    {
        var searchIds = await SearchIdsAsync(filters, cancellationToken);
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);

        // Size: products with a matching in-stock variant of that size, ignoring the size selection.
        var sizeParams = new DynamicParameters();
        var size = Parts.Build(filters, searchIds, "size", sizeParams);
        var sizes = await conn.QueryAsync<FacetRow>(new CommandDefinition(
            $"""
            SELECT fs.value AS Value, fs.value AS Label, count(DISTINCT v.product_id) AS Count
              FROM catalog.variants v
              JOIN catalog.products p ON p.id = v.product_id
              JOIN catalog.variant_facets fs ON fs.variant_id = v.id AND fs.key = 'size' AND fs.in_stock
             WHERE {size.ProductWhere} AND {size.VariantWhere}
             GROUP BY fs.value
             ORDER BY min(v.size_sort), fs.value
            """, sizeParams, cancellationToken: cancellationToken));

        var colourParams = new DynamicParameters();
        var colour = Parts.Build(filters, searchIds, "colour", colourParams);
        var colours = await conn.QueryAsync<FacetRow>(new CommandDefinition(
            $"""
            SELECT fc.value AS Value, min(c.name) AS Label, count(DISTINCT v.product_id) AS Count
              FROM catalog.variants v
              JOIN catalog.products p ON p.id = v.product_id
              JOIN catalog.colours c ON c.id = v.colour_id
              JOIN catalog.variant_facets fc ON fc.variant_id = v.id AND fc.key = 'colour' AND fc.in_stock
             WHERE {colour.ProductWhere} AND {colour.VariantWhere}
             GROUP BY fc.value
             ORDER BY min(c.name)
            """, colourParams, cancellationToken: cancellationToken));

        // Fit belongs to the product: products with any matching variant, ignoring the fit selection.
        var fitParams = new DynamicParameters();
        var fit = Parts.Build(filters, searchIds, "fit", fitParams);
        var fits = await conn.QueryAsync<FacetRow>(new CommandDefinition(
            $"""
            SELECT lower(p.attributes ->> 'fit') AS Value, min(p.attributes ->> 'fit') AS Label, count(*) AS Count
              FROM catalog.products p
             WHERE {fit.ProductWhere}
               AND p.attributes ->> 'fit' IS NOT NULL
               AND EXISTS (SELECT 1 FROM catalog.variants v WHERE v.product_id = p.id AND {fit.VariantWhere})
             GROUP BY lower(p.attributes ->> 'fit')
             ORDER BY min(p.attributes ->> 'fit')
            """, fitParams, cancellationToken: cancellationToken));

        return new FacetResult(
        [
            new Facet("size", ToValues(sizes)),
            new Facet("colour", ToValues(colours)),
            new Facet("fit", ToValues(fits)),
        ]);
    }

    /// <summary>
    /// Cards for the given products in the given order, skipping any that are not active (wishlist, later "complete the
    /// look"). Unlike the listing, sold-out products are included; the price is the cheapest active variant's.
    /// </summary>
    public async Task<IReadOnlyList<ProductCard>> CardsAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = (await conn.QueryAsync<Row>(new CommandDefinition(
            """
            SELECT p.id AS Id, p.slug AS Slug, p.title AS Title, m.price_minor AS PriceMinor, m.compare_at_minor AS CompareAtMinor
              FROM catalog.products p
              JOIN LATERAL (SELECT v.price_minor, v.compare_at_minor FROM catalog.variants v
                             WHERE v.product_id = p.id AND v.is_active
                             ORDER BY v.price_minor, v.id LIMIT 1) m ON true
             WHERE p.id = ANY(@ids) AND p.status = 'active'
            """, new { ids = ids.Distinct().ToArray() }, cancellationToken: cancellationToken))).ToDictionary(r => r.Id);

        var ordered = ids.Distinct().Where(rows.ContainsKey).Select(id => rows[id]).ToList();
        return await BuildCardsAsync(conn, ordered, cancellationToken);
    }

    private static List<FacetValue> ToValues(IEnumerable<FacetRow> rows) =>
        rows.Select(r => new FacetValue(r.Value, r.Label, r.Count)).ToList();

    private async Task<Guid[]?> SearchIdsAsync(ListingFilters filters, CancellationToken cancellationToken)
    {
        if (filters.Q is null)
        {
            return null;
        }

        var hits = await search.FindAsync(filters.Q, MaxSearchResults, cancellationToken);
        return hits.Select(h => h.Id).ToArray();
    }

    private static bool TryReadKey(string text, SortSpec spec, out object key)
    {
        if (spec.IsTime)
        {
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time))
            {
                key = new DateTimeOffset(time.ToUniversalTime()); // timestamptz, not timestamp
                return true;
            }
        }
        else if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            key = number;
            return true;
        }

        key = 0;
        return false;
    }

    /// <summary>Adds the lead and hover images and in-stock colour swatches for one page of products (two small queries).</summary>
    private static async Task<List<ProductCard>> BuildCardsAsync(NpgsqlConnection conn, List<Row> page, CancellationToken cancellationToken)
    {
        if (page.Count == 0)
        {
            return [];
        }

        var ids = page.Select(r => r.Id).ToArray();

        // The first two ready photos of the product's first colour that has any, in the admin's order (photos without a
        // colour come after the colours).
        var images = (await conn.QueryAsync<ImageRow>(new CommandDefinition(
            """
            SELECT ProductId, Key, Alt, VariantKeys, Position
              FROM (SELECT m.product_id AS ProductId, m.original_key AS Key, m.alt AS Alt, m.variant_keys::text AS VariantKeys,
                           row_number() OVER (PARTITION BY m.product_id, m.colour_id ORDER BY m.sort_order, m.id) AS Position,
                           dense_rank() OVER (PARTITION BY m.product_id ORDER BY coalesce(c.sort_order, 2147483647), m.colour_id) AS ColourRank
                      FROM catalog.media m
                      LEFT JOIN catalog.colours c ON c.id = m.colour_id
                     WHERE m.product_id = ANY(@ids) AND m.status = 'ready') ranked
             WHERE ColourRank = 1 AND Position <= 2
            """, new { ids }, cancellationToken: cancellationToken))).ToLookup(i => i.ProductId);

        var swatches = (await conn.QueryAsync<SwatchRow>(new CommandDefinition(
            """
            SELECT c.product_id AS ProductId, c.name AS Name, c.swatch_hex AS SwatchHex
              FROM catalog.colours c
             WHERE c.product_id = ANY(@ids)
               AND EXISTS (SELECT 1 FROM catalog.variants v
                             JOIN catalog.variant_facets f ON f.variant_id = v.id AND f.key = 'size' AND f.in_stock
                            WHERE v.colour_id = c.id AND v.is_active)
             ORDER BY c.sort_order, c.name
            """, new { ids }, cancellationToken: cancellationToken))).ToLookup(s => s.ProductId);

        static CardImage? Card(ImageRow? row)
        {
            if (row is null)
            {
                return null;
            }

            using var doc = JsonDocument.Parse(row.VariantKeys);
            return new CardImage(row.Key, row.Alt, doc.RootElement.Clone());
        }

        return page.Select(r =>
        {
            var photos = images[r.Id].OrderBy(i => i.Position).ToList();
            return new ProductCard(
                r.Id, r.Slug, r.Title, r.PriceMinor, r.CompareAtMinor, Card(photos.ElementAtOrDefault(0)), Card(photos.ElementAtOrDefault(1)),
                swatches[r.Id].Select(s => new ColourSwatch(s.Name, s.SwatchHex)).ToList());
        }).ToList();
    }

    private sealed record SortSpec(string Expression, bool Desc, bool IsTime);

    private sealed class Row
    {
        public Guid Id { get; set; }

        public string Slug { get; set; } = "";

        public string Title { get; set; } = "";

        public long PriceMinor { get; set; }

        public long? CompareAtMinor { get; set; }

        public DateTime? SortTime { get; set; }

        public long? SortNumber { get; set; }
    }

    private sealed class ImageRow
    {
        public Guid ProductId { get; set; }

        public string Key { get; set; } = "";

        public string Alt { get; set; } = "";

        public string VariantKeys { get; set; } = "{}";

        public long Position { get; set; }
    }

    private sealed class SwatchRow
    {
        public Guid ProductId { get; set; }

        public string Name { get; set; } = "";

        public string SwatchHex { get; set; } = "";
    }

    private sealed class FacetRow
    {
        public string Value { get; set; } = "";

        public string Label { get; set; } = "";

        public long Count { get; set; }
    }

    /// <summary>The WHERE pieces for one filter set. <c>exclude</c> drops one facet's own selection ("size", "colour" or "fit").</summary>
    private sealed record Parts(string ProductWhere, string VariantWhere)
    {
        public string MatchedCte =>
            $"""
            WITH matched AS (
              SELECT v.product_id, min(v.price_minor) AS price_minor,
                     (array_agg(v.compare_at_minor ORDER BY v.price_minor, v.id))[1] AS compare_at_minor
                FROM catalog.variants v
               WHERE {VariantWhere}
               GROUP BY v.product_id)
            """;

        public static Parts Build(ListingFilters f, Guid[]? searchIds, string? exclude, DynamicParameters parameters)
        {
            var product = new List<string> { "p.status = 'active'" };
            var variant = new List<string> { "v.is_active" };

            if (f.Category is not null)
            {
                parameters.Add("category", f.Category);
                product.Add(
                    """
                    p.id IN (SELECT pc.product_id FROM catalog.product_categories pc
                              WHERE pc.category_id IN (
                                    WITH RECURSIVE tree AS (
                                      SELECT id FROM catalog.categories WHERE slug = @category
                                      UNION ALL
                                      SELECT c.id FROM catalog.categories c JOIN tree t ON c.parent_id = t.id)
                                    SELECT id FROM tree))
                    """);
            }

            if (f.Collection is not null)
            {
                parameters.Add("collection", f.Collection);
                product.Add(
                    """
                    p.id IN (SELECT cp.product_id FROM catalog.collection_products cp
                               JOIN catalog.collections c ON c.id = cp.collection_id WHERE c.slug = @collection)
                    """);
            }

            if (searchIds is not null)
            {
                parameters.Add("searchIds", searchIds);
                product.Add("p.id = ANY(@searchIds)");
            }

            if (f.Fits.Count > 0 && exclude != "fit")
            {
                parameters.Add("fits", f.Fits.ToArray());
                product.Add("lower(p.attributes ->> 'fit') = ANY(@fits)");
            }

            // Every variant must be in stock: a size row is the stock gate even when no size is selected.
            if (f.Sizes.Count > 0 && exclude != "size")
            {
                parameters.Add("sizes", f.Sizes.ToArray());
                variant.Add(Facet("size", "AND f.value = ANY(@sizes)"));
            }
            else
            {
                variant.Add(Facet("size", ""));
            }

            if (f.Colours.Count > 0 && exclude != "colour")
            {
                parameters.Add("colours", f.Colours.ToArray());
                variant.Add(Facet("colour", "AND f.value = ANY(@colours)"));
            }

            if (f.PriceMin is { } min)
            {
                parameters.Add("priceMin", min);
                variant.Add("v.price_minor >= @priceMin");
            }

            if (f.PriceMax is { } max)
            {
                parameters.Add("priceMax", max);
                variant.Add("v.price_minor <= @priceMax");
            }

            return new Parts(string.Join(" AND ", product), string.Join(" AND ", variant));
        }

        private static string Facet(string key, string valueCondition) =>
            $"EXISTS (SELECT 1 FROM catalog.variant_facets f WHERE f.variant_id = v.id AND f.key = '{key}' AND f.in_stock {valueCondition})";
    }
}
