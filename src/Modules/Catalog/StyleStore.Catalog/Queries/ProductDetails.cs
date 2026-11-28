using System.Text.Json;
using Dapper;
using Npgsql;

namespace StyleStore.Catalog.Queries;

/// <summary>Reads for the product page: static detail by slug, live price and stock by id. Only active products are visible.</summary>
public sealed class ProductDetails(NpgsqlDataSource dataSource)
{
    /// <param name="anyStatus">True for the admin preview: drafts and archived products are shown too.</param>
    public async Task<ProductDetail?> GetBySlugAsync(string slug, CancellationToken cancellationToken = default, bool anyStatus = false)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);

        var head = await conn.QuerySingleOrDefaultAsync<HeadRow>(new CommandDefinition(
            """
            SELECT p.id AS Id, p.slug AS Slug, p.title AS Title, p.description AS Description, p.product_type AS ProductType,
                   p.attributes::text AS Attributes, p.model_info AS ModelInfo, p.seo_title AS SeoTitle,
                   p.seo_description AS SeoDescription, p.published_at AS PublishedAt,
                   b.name AS BrandName, b.slug AS BrandSlug, sc.name AS ChartName, sc.measurements::text AS ChartMeasurements
              FROM catalog.products p
              LEFT JOIN catalog.brands b ON b.id = p.brand_id
              LEFT JOIN catalog.size_charts sc ON sc.id = p.size_chart_id
             WHERE p.slug = @slug AND (@anyStatus OR p.status = 'active')
            """, new { slug = slug.ToLowerInvariant(), anyStatus }, cancellationToken: cancellationToken));
        if (head is null)
        {
            return null;
        }

        var id = head.Id;
        var categories = await conn.QueryAsync<CategoryRef>(new CommandDefinition(
            """
            SELECT c.slug AS Slug, c.name AS Name
              FROM catalog.product_categories pc JOIN catalog.categories c ON c.id = pc.category_id
             WHERE pc.product_id = @id ORDER BY c.sort_order, c.name
            """, new { id }, cancellationToken: cancellationToken));

        var variants = (await conn.QueryAsync<VariantRow>(new CommandDefinition(
            """
            SELECT id AS Id, colour_id AS ColourId, size AS Size, size_sort AS SizeSort, price_minor AS PriceMinor, compare_at_minor AS CompareAtMinor
              FROM catalog.variants WHERE product_id = @id AND is_active ORDER BY size_sort, size, id
            """, new { id }, cancellationToken: cancellationToken))).ToList();

        var colourRows = await conn.QueryAsync<DetailColour>(new CommandDefinition(
            "SELECT id AS Id, name AS Name, swatch_hex AS SwatchHex FROM catalog.colours WHERE product_id = @id ORDER BY sort_order, name",
            new { id }, cancellationToken: cancellationToken));
        var sellable = variants.Select(v => v.ColourId).ToHashSet();
        var colours = colourRows.Where(c => sellable.Contains(c.Id)).ToList();

        var media = (await conn.QueryAsync<MediaRow>(new CommandDefinition(
            """
            SELECT id AS Id, colour_id AS ColourId, kind AS Kind, alt AS Alt, width AS Width, height AS Height,
                   original_key AS Key, variant_keys::text AS VariantKeys
              FROM catalog.media WHERE product_id = @id AND status = 'ready' ORDER BY sort_order, id
            """, new { id }, cancellationToken: cancellationToken))).ToList();

        var cheapest = variants.OrderBy(v => v.PriceMinor).ThenBy(v => v.Id).FirstOrDefault();

        return new ProductDetail(
            head.Id, head.Slug, head.Title, head.Description, head.ProductType,
            head.BrandName is null ? null : new BrandRef(head.BrandName, head.BrandSlug!),
            Parse(head.Attributes),
            head.ModelInfo, head.SeoTitle, head.SeoDescription, head.PublishedAt,
            cheapest?.PriceMinor ?? 0, cheapest?.CompareAtMinor,
            categories.ToList(),
            colours,
            variants.Select(v => v.Size).Distinct().ToList(),
            variants.Select(v => new DetailVariant(v.Id, v.ColourId, v.Size)).ToList(),
            media.Select(m => new DetailMedia(m.Id, m.ColourId, m.Kind, m.Alt, m.Width, m.Height, m.Key, Parse(m.VariantKeys))).ToList(),
            head.ChartName is null ? null : new SizeChartInfo(head.ChartName, Parse(head.ChartMeasurements ?? "{}")));
    }

    /// <summary>Live price and stock for an active product, or null if there is no such product.</summary>
    public async Task<AvailabilityResult?> GetAvailabilityAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);

        var exists = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM catalog.products WHERE id = @productId AND status = 'active')",
            new { productId }, cancellationToken: cancellationToken));
        if (!exists)
        {
            return null;
        }

        // inventory.stock is read in SQL on purpose: Catalog has no code reference to Inventory.
        var rows = await conn.QueryAsync<StockRow>(new CommandDefinition(
            """
            SELECT v.id AS VariantId, v.colour_id AS ColourId, v.size AS Size, v.price_minor AS PriceMinor,
                   v.compare_at_minor AS CompareAtMinor,
                   coalesce(s.on_hand - s.reserved, 0) AS Available, coalesce(s.low_stock_threshold, 0) AS LowThreshold
              FROM catalog.variants v
              JOIN catalog.colours c ON c.id = v.colour_id
              LEFT JOIN inventory.stock s ON s.variant_id = v.id
             WHERE v.product_id = @productId AND v.is_active
             ORDER BY c.sort_order, c.name, v.size_sort, v.size, v.id
            """, new { productId }, cancellationToken: cancellationToken));

        return new AvailabilityResult(rows.Select(r =>
        {
            var (stock, left) = r.Available <= 0 ? ("out", (int?)null)
                : r.Available <= r.LowThreshold ? ("low", r.Available)
                : ("in_stock", null);
            return new VariantAvailability(r.VariantId, r.ColourId, r.Size, r.PriceMinor, r.CompareAtMinor, stock, left);
        }).ToList());
    }

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private sealed class HeadRow
    {
        public Guid Id { get; set; }

        public string Slug { get; set; } = "";

        public string Title { get; set; } = "";

        public string Description { get; set; } = "";

        public string ProductType { get; set; } = "";

        public string Attributes { get; set; } = "{}";

        public string? ModelInfo { get; set; }

        public string? SeoTitle { get; set; }

        public string? SeoDescription { get; set; }

        public DateTimeOffset? PublishedAt { get; set; }

        public string? BrandName { get; set; }

        public string? BrandSlug { get; set; }

        public string? ChartName { get; set; }

        public string? ChartMeasurements { get; set; }
    }

    private sealed class VariantRow
    {
        public Guid Id { get; set; }

        public Guid ColourId { get; set; }

        public string Size { get; set; } = "";

        public int SizeSort { get; set; }

        public long PriceMinor { get; set; }

        public long? CompareAtMinor { get; set; }
    }

    private sealed class MediaRow
    {
        public Guid Id { get; set; }

        public Guid? ColourId { get; set; }

        public string Kind { get; set; } = "";

        public string Alt { get; set; } = "";

        public int? Width { get; set; }

        public int? Height { get; set; }

        public string Key { get; set; } = "";

        public string VariantKeys { get; set; } = "{}";
    }

    private sealed class StockRow
    {
        public Guid VariantId { get; set; }

        public Guid ColourId { get; set; }

        public string Size { get; set; } = "";

        public long PriceMinor { get; set; }

        public long? CompareAtMinor { get; set; }

        public int Available { get; set; }

        public int LowThreshold { get; set; }
    }
}
