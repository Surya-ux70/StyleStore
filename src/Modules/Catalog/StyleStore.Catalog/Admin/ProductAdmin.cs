using System.Globalization;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Catalog.Domain;
using StyleStore.Catalog.Infrastructure;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Catalog.Admin;

public sealed record AdminColour(Guid Id, string Name, string SwatchHex, int SortOrder);

public sealed record AdminVariant(
    Guid Id, Guid ColourId, string Size, int SizeSort, string Sku, string? Barcode, long PriceMinor, long? CompareAtMinor, bool IsActive,
    int OnHand, int Reserved, int WeightGrams);

public sealed record AdminMedia(
    Guid Id, Guid? ColourId, string Kind, string Status, string Alt, int SortOrder, JsonElement VariantKeys, int? Width, int? Height,
    string? FailureReason, string? FileName);

/// <summary>Everything the product editor shows.</summary>
public sealed record AdminProduct(
    Guid Id, string Slug, string Title, string Description, string ProductType, Guid? BrandId, Guid[] CategoryIds, JsonElement Attributes,
    string? ModelInfo, Guid? SizeChartId, string[] Tags, string? SeoTitle, string? SeoDescription, string HsnCode, string Status,
    DateTimeOffset? PublishedAt, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    IReadOnlyList<AdminColour> Colours, IReadOnlyList<AdminVariant> Variants, IReadOnlyList<AdminMedia> Media);

public sealed record AdminProductRow(
    Guid Id, string Slug, string Title, string Status, string ProductType, long? PriceFrom, int VariantCount, long Available, string? Thumbnail,
    DateTimeOffset UpdatedAt);

public sealed record AdminProductPage(IReadOnlyList<AdminProductRow> Items, string? NextCursor, long Total);

public sealed record ProductListQuery(string? Q, string? Status, Guid? CategoryId, string? Stock, string? Cursor, int Limit);

public enum StatusAction
{
    Publish,
    Unpublish,
    Archive,
}

public sealed record BulkStatusResult(Guid Id, bool Ok, string? Status, IReadOnlyList<string> Problems);

/// <summary>
/// The admin's product operations (build plan 7.2, admin API "Products"). Every write is audited with before and after, and
/// emits ProductChanged, so facets are rebuilt and the storefront revalidated.
/// </summary>
public sealed class ProductAdmin(CommerceDbContext db, NpgsqlDataSource dataSource, IOutbox outbox, IAuditLog audit, IClock clock)
{
    public const int DefaultLimit = 25;
    public const int MaxLimit = 100;

    public async Task<AdminProductPage> ListAsync(ProductListQuery query, CancellationToken cancellationToken = default)
    {
        var (cursorTime, cursorId) = DecodeCursor(query.Cursor);
        var q = string.IsNullOrWhiteSpace(query.Q) ? null : query.Q.Trim();
        var parameters = new
        {
            q = q is null ? null : q.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal),
            slug = q?.ToLowerInvariant(),
            status = query.Status,
            categoryId = query.CategoryId,
            stock = query.Stock,
            cursorTime,
            cursorId,
            take = query.Limit + 1,
        };
        const string from =
            """
              FROM catalog.products p
              LEFT JOIN LATERAL (
                    SELECT min(v.price_minor) FILTER (WHERE v.is_active) AS price_from, count(*) AS variant_count,
                           coalesce(sum(greatest(s.on_hand - s.reserved, 0)) FILTER (WHERE v.is_active), 0) AS available,
                           bool_or(v.is_active AND s.on_hand - s.reserved BETWEEN 1 AND s.low_stock_threshold) AS any_low
                      FROM catalog.variants v LEFT JOIN inventory.stock s ON s.variant_id = v.id
                     WHERE v.product_id = p.id) agg ON true
             WHERE (@status::text IS NULL OR p.status = @status)
               AND (@q::text IS NULL OR p.title ILIKE '%' || @q || '%'
                    OR p.slug = @slug
                    OR EXISTS (SELECT 1 FROM catalog.variants v WHERE v.product_id = p.id AND v.sku ILIKE @q || '%'))
               AND (@categoryId::uuid IS NULL OR EXISTS (SELECT 1 FROM catalog.product_categories pc WHERE pc.product_id = p.id AND pc.category_id = @categoryId))
               AND (@stock::text IS NULL OR (@stock = 'in' AND agg.available > 0) OR (@stock = 'out' AND agg.available = 0) OR (@stock = 'low' AND coalesce(agg.any_low, false)))
            """;

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var rows = (await conn.QueryAsync<Row>(new CommandDefinition(
            $"""
            SELECT p.id AS Id, p.slug AS Slug, p.title AS Title, p.status AS Status, p.product_type AS ProductType,
                   agg.price_from AS PriceFrom, agg.variant_count::int AS VariantCount, agg.available AS Available,
                   (SELECT coalesce(m.variant_keys -> 'thumb' ->> 'webp', m.variant_keys -> 'card' ->> 'webp')
                      FROM catalog.media m WHERE m.product_id = p.id AND m.status = 'ready' ORDER BY m.sort_order, m.id LIMIT 1) AS Thumbnail,
                   p.updated_at AS UpdatedAt
            {from}
               AND (@cursorTime::timestamptz IS NULL OR (p.updated_at, p.id) < (@cursorTime, @cursorId))
             ORDER BY p.updated_at DESC, p.id DESC
             LIMIT @take
            """, parameters, cancellationToken: cancellationToken))).ToList();
        var total = await conn.ExecuteScalarAsync<long>(new CommandDefinition($"SELECT count(*) {from}", parameters, cancellationToken: cancellationToken));

        var page = rows.Take(query.Limit)
            .Select(r => new AdminProductRow(r.Id, r.Slug, r.Title, r.Status, r.ProductType, r.PriceFrom, r.VariantCount, r.Available, r.Thumbnail, r.UpdatedAt))
            .ToList();
        var next = rows.Count > query.Limit ? EncodeCursor(page[^1].UpdatedAt, page[^1].Id) : null;
        return new AdminProductPage(page, next, total);
    }

    public async Task<AdminProduct?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var product = await db.Set<Product>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (product is null)
        {
            return null;
        }

        var categoryIds = await db.Set<ProductCategory>().Where(c => c.ProductId == id).Select(c => c.CategoryId).ToArrayAsync(cancellationToken);
        var colours = await db.Set<Colour>().AsNoTracking().Where(c => c.ProductId == id).OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new AdminColour(c.Id, c.Name, c.SwatchHex, c.SortOrder)).ToListAsync(cancellationToken);
        var media = await db.Set<Media>().AsNoTracking().Where(m => m.ProductId == id && m.Status != MediaStatus.Deleted)
            .OrderBy(m => m.SortOrder).ThenBy(m => m.CreatedAt).ToListAsync(cancellationToken);

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        // Stock lives in the inventory schema; read here so the editor shows on-hand per cell (no code reference to Inventory).
        var variants = await conn.QueryAsync<AdminVariant>(new CommandDefinition(
            """
            SELECT v.id AS Id, v.colour_id AS ColourId, v.size AS Size, v.size_sort AS SizeSort, v.sku AS Sku, v.barcode AS Barcode,
                   v.price_minor AS PriceMinor, v.compare_at_minor AS CompareAtMinor, v.is_active AS IsActive,
                   coalesce(s.on_hand, 0) AS OnHand, coalesce(s.reserved, 0) AS Reserved, v.weight_grams AS WeightGrams
              FROM catalog.variants v LEFT JOIN inventory.stock s ON s.variant_id = v.id
             WHERE v.product_id = @id
             ORDER BY v.size_sort, v.size, v.id
            """, new { id }, cancellationToken: cancellationToken));

        return new AdminProduct(
            product.Id, product.Slug, product.Title, product.Description, product.ProductType, product.BrandId, categoryIds, Json(product.AttributesJson),
            product.ModelInfo, product.SizeChartId, product.Tags, product.SeoTitle, product.SeoDescription, product.HsnCode,
            product.Status.ToString().ToLowerInvariant(), product.PublishedAt, product.CreatedAt, product.UpdatedAt,
            colours, variants.ToList(),
            media.Select(m => new AdminMedia(m.Id, m.ColourId, m.Kind.ToString().ToLowerInvariant(), m.Status.ToString().ToLowerInvariant(), m.Alt,
                m.SortOrder, Json(m.VariantKeysJson), m.Width, m.Height, m.FailureReason, m.FileName)).ToList());
    }

    public async Task<AdminResult<AdminProduct>> CreateAsync(Guid actorId, ProductDetailsInput? input, CancellationToken cancellationToken = default)
    {
        var (details, type, errors) = await CheckAsync(input, null, cancellationToken);
        if (details is null)
        {
            return AdminResult<AdminProduct>.Invalid(errors);
        }

        var now = clock.UtcNow;
        var product = new Product
        {
            Id = Guid.CreateVersion7(),
            Slug = details.Slug ?? await UniqueSlugAsync(details.Title, cancellationToken),
            Title = details.Title,
            ProductType = details.ProductType,
            HsnCode = details.HsnCode ?? type!.HsnCode,
            Status = ProductStatus.Draft,
            CreatedAt = now,
            UpdatedAt = now,
        };
        Apply(product, details);
        db.Add(product);
        db.AddRange(details.CategoryIds.Select(c => new ProductCategory { ProductId = product.Id, CategoryId = c }));
        audit.Record(Actor(actorId), "product.created", "product", product.Id.ToString(), after: Snapshot(product, details.CategoryIds));
        outbox.Enqueue(ProductChangedHandler.Type, new { productId = product.Id });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<AdminProduct>.Created((await GetAsync(product.Id, cancellationToken))!);
    }

    public async Task<AdminResult<AdminProduct>> UpdateAsync(Guid actorId, Guid id, ProductDetailsInput? input, CancellationToken cancellationToken = default)
    {
        var product = await db.Set<Product>().FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (product is null)
        {
            return AdminResult<AdminProduct>.NotFound();
        }

        var (details, type, errors) = await CheckAsync(input, id, cancellationToken);
        if (details is null)
        {
            return AdminResult<AdminProduct>.Invalid(errors);
        }

        var categories = await db.Set<ProductCategory>().Where(c => c.ProductId == id).ToListAsync(cancellationToken);
        var before = Snapshot(product, [.. categories.Select(c => c.CategoryId)]);

        product.Title = details.Title;
        product.Slug = details.Slug ?? product.Slug;
        product.ProductType = details.ProductType;
        product.HsnCode = details.HsnCode ?? (string.IsNullOrEmpty(product.HsnCode) ? type!.HsnCode : product.HsnCode);
        Apply(product, details);
        product.UpdatedAt = clock.UtcNow;
        db.RemoveRange(categories.Where(c => !details.CategoryIds.Contains(c.CategoryId)));
        db.AddRange(details.CategoryIds.Where(c => categories.All(e => e.CategoryId != c)).Select(c => new ProductCategory { ProductId = id, CategoryId = c }));

        audit.Record(Actor(actorId), "product.updated", "product", id.ToString(), before, Snapshot(product, details.CategoryIds));
        outbox.Enqueue(ProductChangedHandler.Type, new { productId = id });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<AdminProduct>.Ok((await GetAsync(id, cancellationToken))!);
    }

    /// <summary>What stops a product from being published (build plan 7.2). Empty means it can go live.</summary>
    public async Task<IReadOnlyList<string>> PublishProblemsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var problems = new List<string>();
        var product = await db.Set<Product>().AsNoTracking().FirstAsync(p => p.Id == id, cancellationToken);
        var colourWithPhoto = await db.Set<Media>().AnyAsync(
            m => m.ProductId == id && m.Status == MediaStatus.Ready && m.ColourId != null && db.Set<Colour>().Any(c => c.Id == m.ColourId && c.ProductId == id),
            cancellationToken);
        if (!colourWithPhoto)
        {
            problems.Add("Add at least one colour with a ready photo.");
        }

        if (!await db.Set<Variant>().AnyAsync(v => v.ProductId == id && v.IsActive && v.PriceMinor > 0, cancellationToken))
        {
            problems.Add("Add at least one active size with a price.");
        }

        var type = await db.Set<ProductType>().AsNoTracking().FirstOrDefaultAsync(t => t.Slug == product.ProductType, cancellationToken);
        if (type?.RequiresSizeChart == true && product.SizeChartId is null)
        {
            problems.Add($"Choose a size chart ({type.Name.ToLowerInvariant()} products need one).");
        }

        return problems;
    }

    public async Task<AdminResult<AdminProduct>> ChangeStatusAsync(Guid actorId, Guid id, StatusAction action, CancellationToken cancellationToken = default)
    {
        var product = await db.Set<Product>().FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (product is null)
        {
            return AdminResult<AdminProduct>.NotFound();
        }

        var target = action switch
        {
            StatusAction.Publish => ProductStatus.Active,
            StatusAction.Unpublish => ProductStatus.Draft,
            _ => ProductStatus.Archived,
        };
        if (action == StatusAction.Unpublish && product.Status != ProductStatus.Active)
        {
            return AdminResult<AdminProduct>.Invalid("status", "Only a published product can be unpublished.");
        }

        if (action == StatusAction.Publish && await PublishProblemsAsync(id, cancellationToken) is { Count: > 0 } problems)
        {
            return AdminResult<AdminProduct>.Invalid(new Dictionary<string, string[]> { ["publish"] = [.. problems] });
        }

        var before = product.Status.ToString().ToLowerInvariant();
        product.Status = target;
        var now = clock.UtcNow;
        product.PublishedAt = target == ProductStatus.Active ? product.PublishedAt ?? now : product.PublishedAt;
        product.UpdatedAt = now;
        var verb = action switch { StatusAction.Publish => "product.published", StatusAction.Unpublish => "product.unpublished", _ => "product.archived" };
        audit.Record(Actor(actorId), verb, "product", id.ToString(),
            new { status = before }, new { status = target.ToString().ToLowerInvariant() });
        outbox.Enqueue(ProductChangedHandler.Type, new { productId = id });
        await db.SaveChangesAsync(cancellationToken);
        return AdminResult<AdminProduct>.Ok((await GetAsync(id, cancellationToken))!);
    }

    /// <summary>Applies one status change to many products; each succeeds or fails on its own.</summary>
    public async Task<IReadOnlyList<BulkStatusResult>> BulkStatusAsync(Guid actorId, IReadOnlyList<Guid> ids, StatusAction action, CancellationToken cancellationToken = default)
    {
        var results = new List<BulkStatusResult>();
        foreach (var id in ids.Distinct())
        {
            db.ChangeTracker.Clear();
            var result = await ChangeStatusAsync(actorId, id, action, cancellationToken);
            results.Add(result.Outcome switch
            {
                AdminOutcome.Ok => new BulkStatusResult(id, true, result.Value!.Status, []),
                AdminOutcome.NotFound => new BulkStatusResult(id, false, null, ["Product not found."]),
                _ => new BulkStatusResult(id, false, null, [.. result.Errors!.Values.SelectMany(v => v)]),
            });
        }

        return results;
    }

    private async Task<(CheckedProductDetails? Details, ProductType? Type, Dictionary<string, string[]> Errors)> CheckAsync(
        ProductDetailsInput? input, Guid? productId, CancellationToken cancellationToken)
    {
        var typeSlug = (input?.ProductType ?? "").Trim().ToLowerInvariant();
        var type = typeSlug.Length == 0 ? null : await db.Set<ProductType>().AsNoTracking().FirstOrDefaultAsync(t => t.Slug == typeSlug, cancellationToken);
        var details = ProductInput.Check(input, type is null ? null : ProductInput.ParseSchema(type.AttributeSchemaJson), out var errors);
        if (details is null)
        {
            return (null, type, errors);
        }

        if (details.Slug is not null && await db.Set<Product>().AnyAsync(p => p.Slug == details.Slug && p.Id != productId, cancellationToken))
        {
            errors["slug"] = ["Another product already uses this slug."];
        }

        if (details.BrandId is { } brand && !await db.Set<Brand>().AnyAsync(b => b.Id == brand, cancellationToken))
        {
            errors["brandId"] = ["Unknown brand."];
        }

        if (details.SizeChartId is { } chart && !await db.Set<SizeChart>().AnyAsync(c => c.Id == chart, cancellationToken))
        {
            errors["sizeChartId"] = ["Unknown size chart."];
        }

        if (details.CategoryIds.Length > 0 &&
            await db.Set<Category>().CountAsync(c => details.CategoryIds.Contains(c.Id), cancellationToken) != details.CategoryIds.Length)
        {
            errors["categoryIds"] = ["One or more categories do not exist."];
        }

        if (details.HsnCode is null && string.IsNullOrEmpty(type!.HsnCode) && productId is null)
        {
            errors["hsnCode"] = ["Enter the HSN code (this product type has no default)."];
        }

        return errors.Count > 0 ? (null, type, errors) : (details, type, errors);
    }

    private async Task<string> UniqueSlugAsync(string title, CancellationToken cancellationToken)
    {
        var baseSlug = Slugs.From(title);
        if (baseSlug.Length == 0)
        {
            baseSlug = "product-" + Guid.NewGuid().ToString("N")[..8];
        }

        var taken = await db.Set<Product>().Where(p => p.Slug == baseSlug || p.Slug.StartsWith(baseSlug + "-")).Select(p => p.Slug).ToListAsync(cancellationToken);
        if (!taken.Contains(baseSlug))
        {
            return baseSlug;
        }

        for (var n = 2; ; n++)
        {
            var candidate = $"{baseSlug}-{n}";
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    internal static void Apply(Product product, CheckedProductDetails details)
    {
        product.Description = details.Description;
        product.BrandId = details.BrandId;
        product.AttributesJson = JsonSerializer.Serialize(details.Attributes);
        product.ModelInfo = details.ModelInfo;
        product.SizeChartId = details.SizeChartId;
        product.Tags = details.Tags;
        product.SeoTitle = details.SeoTitle;
        product.SeoDescription = details.SeoDescription;
        if (details.HsnCode is not null)
        {
            product.HsnCode = details.HsnCode;
        }
    }

    internal static object Snapshot(Product p, Guid[] categoryIds) => new
    {
        p.Title,
        p.Slug,
        p.ProductType,
        p.BrandId,
        categoryIds,
        attributes = Json(p.AttributesJson),
        p.ModelInfo,
        p.SizeChartId,
        p.Tags,
        p.SeoTitle,
        p.SeoDescription,
        p.HsnCode,
        status = p.Status.ToString().ToLowerInvariant(),
        descriptionLength = p.Description.Length,
    };

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        return doc.RootElement.Clone();
    }

    public static string Actor(Guid adminId) => $"admin:{adminId}";

    private static string EncodeCursor(DateTimeOffset time, Guid id) =>
        WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes($"{time.UtcTicks.ToString(CultureInfo.InvariantCulture)}|{id}"));

    /// <summary>Null values when there is no cursor; throws FormatException for a cursor that is not ours.</summary>
    public static (DateTimeOffset? Time, Guid? Id) DecodeCursor(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return (null, null);
        }

        var parts = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(cursor)).Split('|');
        return parts.Length == 2 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && Guid.TryParse(parts[1], out var id)
            ? (new DateTimeOffset(ticks, TimeSpan.Zero), id)
            : throw new FormatException("Not a product list cursor.");
    }

    private sealed class Row
    {
        public Guid Id { get; set; }

        public string Slug { get; set; } = "";

        public string Title { get; set; } = "";

        public string Status { get; set; } = "";

        public string ProductType { get; set; } = "";

        public long? PriceFrom { get; set; }

        public int VariantCount { get; set; }

        public long Available { get; set; }

        public string? Thumbnail { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }
    }
}
