using System.Text.Json;
using Dapper;
using Npgsql;

namespace StyleStore.Cart;

/// <summary>The line's photo: the first ready photo of its colour (or of the product), with the worker's sizes.</summary>
public sealed record CartImage(string Key, string Alt, JsonElement Variants);

/// <summary>Another size of the same colour, for the size changer in the bag.</summary>
public sealed record CartSizeOption(Guid VariantId, string Size, string Stock);

/// <summary>
/// One bag line as shoppers see it, with today's price and stock.
/// <see cref="Problem"/>: null, "unavailable" (no longer sold), "sold_out", or "only_left" (fewer than the quantity are
/// left; <see cref="Left"/> says how many). Lines with a problem are left out of the totals and block checkout.
/// </summary>
public sealed record CartLineView(
    Guid LineId, Guid VariantId, Guid ProductId, string Slug, string Title, string Colour, string Size, string Sku, int Quantity,
    long UnitPriceMinor, long? CompareAtMinor, long LineTotalMinor, CartImage? Image, string Stock, int? Left, int MaxQuantity,
    string? Problem, IReadOnlyList<CartSizeOption> Sizes);

/// <summary>Money for the bag, all in paise. Sale savings are MRP minus price; coupon savings come on top.</summary>
public sealed record CartTotals(
    long MrpMinor, long SaleDiscountMinor, long CouponDiscountMinor, long SubtotalMinor, long ShippingMinor, long TotalMinor, long SavingsMinor);

/// <summary>The coupon on the bag. <see cref="Error"/> says why it gives nothing right now (for example a minimum not met).</summary>
public sealed record CartCoupon(string Code, string Description, long DiscountMinor, bool FreeShipping, string? Error);

/// <summary>How far the bag is from free delivery; null when there is no free-delivery threshold.</summary>
public sealed record FreeShippingProgress(long ThresholdMinor, long RemainingMinor);

/// <summary>GET /cart and the answer to every bag change.</summary>
public sealed record CartResponse(
    IReadOnlyList<CartLineView> Lines, int ItemCount, CartCoupon? Coupon, CartTotals Totals, FreeShippingProgress? FreeShipping, bool CanCheckout)
{
    public static CartResponse Empty { get; } = new([], 0, null, new CartTotals(0, 0, 0, 0, 0, 0, 0), null, false);
}

/// <summary>A line read from the database with live price and stock; also used by checkout.</summary>
public sealed record PricedLine(
    Guid LineId, Guid VariantId, Guid ProductId, string Slug, string Title, Guid ColourId, string Colour, string Size, string Sku,
    string HsnCode, int Quantity, long PriceMinor, long? CompareAtMinor, bool Sellable, int Available, int LowThreshold)
{
    public string? Problem => !Sellable ? "unavailable" : Available <= 0 ? "sold_out" : Available < Quantity ? "only_left" : null;
}

/// <summary>Reads a bag's lines with live price, stock, photo and the other sizes of each colour (three small queries).</summary>
public sealed class CartReader(NpgsqlDataSource dataSource)
{
    public async Task<List<PricedLine>> LinesAsync(Guid cartId, CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        return await LinesAsync(conn, cartId, cancellationToken);
    }

    internal static async Task<List<PricedLine>> LinesAsync(NpgsqlConnection conn, Guid cartId, CancellationToken cancellationToken)
    {
        // inventory.stock and catalog tables are read in SQL on purpose: Cart has no code reference to those modules.
        var rows = await conn.QueryAsync<LineRow>(new CommandDefinition(
            """
            SELECT l.id AS LineId, l.variant_id AS VariantId, v.product_id AS ProductId, p.slug AS Slug, p.title AS Title,
                   v.colour_id AS ColourId, c.name AS Colour, v.size AS Size, v.sku AS Sku, p.hsn_code AS HsnCode,
                   l.quantity AS Quantity, v.price_minor AS PriceMinor, v.compare_at_minor AS CompareAtMinor,
                   (v.is_active AND p.status = 'active') AS Sellable,
                   coalesce(s.on_hand - s.reserved, 0) AS Available, coalesce(s.low_stock_threshold, 0) AS LowThreshold
              FROM cart.cart_lines l
              JOIN catalog.variants v ON v.id = l.variant_id
              JOIN catalog.products p ON p.id = v.product_id
              JOIN catalog.colours c ON c.id = v.colour_id
              LEFT JOIN inventory.stock s ON s.variant_id = v.id
             WHERE l.cart_id = @cartId
             ORDER BY l.added_at, l.id
            """, new { cartId }, cancellationToken: cancellationToken));
        return rows.Select(r => new PricedLine(
            r.LineId, r.VariantId, r.ProductId, r.Slug, r.Title, r.ColourId, r.Colour, r.Size, r.Sku, r.HsnCode, r.Quantity,
            r.PriceMinor, r.CompareAtMinor, r.Sellable, r.Available, r.LowThreshold)).ToList();
    }

    /// <summary>Line views for the lines given (photo and size options added).</summary>
    public async Task<List<CartLineView>> ViewsAsync(Guid cartId, IReadOnlyList<PricedLine> lines, CancellationToken cancellationToken = default)
    {
        if (lines.Count == 0)
        {
            return [];
        }

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var images = (await conn.QueryAsync<ImageRow>(new CommandDefinition(
            """
            SELECT DISTINCT ON (l.id) l.id AS LineId, m.original_key AS Key, m.alt AS Alt, m.variant_keys::text AS VariantKeys
              FROM cart.cart_lines l
              JOIN catalog.variants v ON v.id = l.variant_id
              JOIN catalog.media m ON m.product_id = v.product_id AND m.status = 'ready'
             WHERE l.cart_id = @cartId
             ORDER BY l.id, (m.colour_id IS NOT DISTINCT FROM v.colour_id) DESC, (m.colour_id IS NULL) DESC, m.sort_order, m.id
            """, new { cartId }, cancellationToken: cancellationToken))).ToDictionary(i => i.LineId);

        var colourIds = lines.Select(l => l.ColourId).Distinct().ToArray();
        var sizes = (await conn.QueryAsync<SizeRow>(new CommandDefinition(
            """
            SELECT v.colour_id AS ColourId, v.id AS VariantId, v.size AS Size,
                   coalesce(s.on_hand - s.reserved, 0) AS Available, coalesce(s.low_stock_threshold, 0) AS LowThreshold
              FROM catalog.variants v
              LEFT JOIN inventory.stock s ON s.variant_id = v.id
             WHERE v.colour_id = ANY(@colourIds) AND v.is_active
             ORDER BY v.size_sort, v.size, v.id
            """, new { colourIds }, cancellationToken: cancellationToken))).ToLookup(s => s.ColourId);

        return lines.Select(l =>
        {
            var (stock, left) = StockState(l.Available, l.LowThreshold);
            CartImage? image = null;
            if (images.TryGetValue(l.LineId, out var row))
            {
                using var doc = JsonDocument.Parse(row.VariantKeys);
                image = new CartImage(row.Key, row.Alt, doc.RootElement.Clone());
            }

            var problem = l.Problem;
            var lineTotal = problem is null ? l.PriceMinor * l.Quantity : 0;
            return new CartLineView(
                l.LineId, l.VariantId, l.ProductId, l.Slug, l.Title, l.Colour, l.Size, l.Sku, l.Quantity, l.PriceMinor, l.CompareAtMinor,
                lineTotal, image, stock, problem == "only_left" ? Math.Max(l.Available, 0) : left,
                Math.Clamp(l.Available, 0, CartRules.MaxQuantity), problem,
                sizes[l.ColourId].Select(s => new CartSizeOption(s.VariantId, s.Size, StockState(s.Available, s.LowThreshold).Stock)).ToList());
        }).ToList();
    }

    /// <summary>Same rule as the product page: out at 0, low at or below the threshold, otherwise in stock.</summary>
    internal static (string Stock, int? Left) StockState(int available, int lowThreshold) =>
        available <= 0 ? ("out", null) : available <= lowThreshold ? ("low", available) : ("in_stock", null);

    private sealed class LineRow
    {
        public Guid LineId { get; set; }

        public Guid VariantId { get; set; }

        public Guid ProductId { get; set; }

        public string Slug { get; set; } = "";

        public string Title { get; set; } = "";

        public Guid ColourId { get; set; }

        public string Colour { get; set; } = "";

        public string Size { get; set; } = "";

        public string Sku { get; set; } = "";

        public string HsnCode { get; set; } = "";

        public int Quantity { get; set; }

        public long PriceMinor { get; set; }

        public long? CompareAtMinor { get; set; }

        public bool Sellable { get; set; }

        public int Available { get; set; }

        public int LowThreshold { get; set; }
    }

    private sealed class ImageRow
    {
        public Guid LineId { get; set; }

        public string Key { get; set; } = "";

        public string Alt { get; set; } = "";

        public string VariantKeys { get; set; } = "{}";
    }

    private sealed class SizeRow
    {
        public Guid ColourId { get; set; }

        public Guid VariantId { get; set; }

        public string Size { get; set; } = "";

        public int Available { get; set; }

        public int LowThreshold { get; set; }
    }
}
