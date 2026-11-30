using System.Text.Json;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Orders.Checkout;
using StyleStore.Orders.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Orders;

public sealed record OrderImage(string Key, string Alt, JsonElement Variants);

public sealed record OrderLine(
    Guid ProductId, string? Slug, string Title, string Colour, string Size, string Sku, int Quantity, long UnitPriceMinor, long DiscountMinor,
    long LineTotalMinor, OrderImage? Image);

public sealed record OrderTotals(long SubtotalMinor, long DiscountMinor, long ShippingMinor, long CodFeeMinor, long TaxMinor, long TotalMinor);

public sealed record OrderTimelineEntry(string Status, DateTimeOffset At);

/// <summary>GET /account/orders/{number} (LLD: OrderDetail with a timeline). M5 serves it for the order success page.</summary>
public sealed record OrderDetail(
    string Number, string Status, string PaymentMethod, DateTimeOffset PlacedAt, string? CouponCode, OrderTotals Totals, IReadOnlyList<OrderLine> Items,
    DeliveryAddress Address, IReadOnlyList<OrderTimelineEntry> Timeline);

/// <summary>Reading a customer's order, and the customer's COD confirmation (awaiting_confirmation → confirmed, LLD section 10).</summary>
public sealed class OrderQueries(CommerceDbContext db, NpgsqlDataSource dataSource, IOutbox outbox, IClock clock)
{
    public async Task<OrderDetail?> GetAsync(Guid customerId, string number, CancellationToken cancellationToken = default)
    {
        var order = await db.Set<Order>().AsNoTracking().FirstOrDefaultAsync(o => o.Number == number.ToUpperInvariant() && o.CustomerId == customerId, cancellationToken);
        if (order is null)
        {
            return null;
        }

        var items = await db.Set<OrderItem>().AsNoTracking().Where(i => i.OrderId == order.Id).OrderBy(i => i.Title).ThenBy(i => i.Size).ToListAsync(cancellationToken);
        var timeline = await db.Set<OrderEvent>().AsNoTracking().Where(e => e.OrderId == order.Id).OrderBy(e => e.Id)
            .Select(e => new OrderTimelineEntry(e.ToStatus, e.CreatedAt)).ToListAsync(cancellationToken);

        // Product slugs and photos from the catalog, read in SQL on purpose (no code reference to Catalog).
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var variantIds = items.Select(i => i.VariantId).ToArray();
        var extras = (await conn.QueryAsync<ExtraRow>(new CommandDefinition(
            """
            SELECT DISTINCT ON (v.id) v.id AS VariantId, p.slug AS Slug, m.original_key AS Key, m.alt AS Alt, m.variant_keys::text AS VariantKeys
              FROM catalog.variants v
              JOIN catalog.products p ON p.id = v.product_id
              LEFT JOIN catalog.media m ON m.product_id = v.product_id AND m.status = 'ready'
             WHERE v.id = ANY(@variantIds)
             ORDER BY v.id, (m.colour_id IS NOT DISTINCT FROM v.colour_id) DESC, (m.colour_id IS NULL) DESC, m.sort_order, m.id
            """, new { variantIds }, cancellationToken: cancellationToken))).ToDictionary(r => r.VariantId);

        var lines = items.Select(i =>
        {
            extras.TryGetValue(i.VariantId, out var extra);
            OrderImage? image = null;
            if (extra?.Key is { } key)
            {
                using var doc = JsonDocument.Parse(extra.VariantKeys ?? "{}");
                image = new OrderImage(key, extra.Alt ?? "", doc.RootElement.Clone());
            }

            return new OrderLine(i.ProductId, extra?.Slug, i.Title, i.Colour, i.Size, i.Sku, i.Quantity, i.UnitPriceMinor, i.DiscountMinor,
                i.UnitPriceMinor * i.Quantity - i.DiscountMinor, image);
        }).ToList();

        return new OrderDetail(
            order.Number, order.Status, order.PaymentMethod, order.PlacedAt, order.CouponCode,
            new OrderTotals(order.SubtotalMinor, order.DiscountMinor, order.ShippingMinor, order.CodFeeMinor, order.TaxMinor, order.TotalMinor),
            lines, JsonSerializer.Deserialize<DeliveryAddress>(order.ShippingAddressJson, CheckoutService.Json)!, timeline);
    }

    /// <summary>The customer confirms a COD order that was held for confirmation. Returns the new status, or null when there is no such order.</summary>
    public async Task<string?> ConfirmCodAsync(Guid customerId, string number, CancellationToken cancellationToken = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.Set<Order>().FirstOrDefaultAsync(o => o.Number == number.ToUpperInvariant() && o.CustomerId == customerId, cancellationToken);
        if (order is null)
        {
            return null;
        }

        if (order.Status == OrderStatuses.AwaitingConfirmation)
        {
            order.Status = OrderStatuses.Confirmed;
            order.Version++;
            db.Add(new OrderEvent { OrderId = order.Id, FromStatus = OrderStatuses.AwaitingConfirmation, ToStatus = OrderStatuses.Confirmed, Actor = "customer", CreatedAt = clock.UtcNow });
            outbox.Enqueue("OrderConfirmed", new { orderId = order.Id, number = order.Number });
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }

        return order.Status;
    }

    private sealed class ExtraRow
    {
        public Guid VariantId { get; set; }

        public string? Slug { get; set; }

        public string? Key { get; set; }

        public string? Alt { get; set; }

        public string? VariantKeys { get; set; }
    }
}
