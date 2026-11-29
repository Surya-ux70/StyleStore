using Dapper;
using Npgsql;
using StyleStore.SharedKernel;

namespace StyleStore.Inventory.Alerts;

public enum StockAlertOutcome
{
    Created,
    UnknownVariant,
    InStock,
    NeedsEmail,
    TooMany,
}

/// <summary>
/// "Notify me" on a sold-out size (POST /account/stock-alerts). The alert is emailed, so the customer needs an email on
/// their profile; the store asks for one first. Asking again for the same variant re-arms an alert that was already sent.
/// </summary>
public sealed class StockAlerts(NpgsqlDataSource dataSource, IClock clock)
{
    public const int MaxPending = 50;

    public async Task<(StockAlertOutcome Outcome, DateTimeOffset? CreatedAt)> SubscribeAsync(Guid customerId, Guid variantId, CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var found = await conn.QueryFirstOrDefaultAsync<VariantRow>(new CommandDefinition(
            """
            SELECT (v.is_active AND p.status = 'active') AS Sellable, coalesce(s.on_hand - s.reserved, 0) AS Available
              FROM catalog.variants v
              JOIN catalog.products p ON p.id = v.product_id
              LEFT JOIN inventory.stock s ON s.variant_id = v.id
             WHERE v.id = @variantId
            """, new { variantId }, cancellationToken: cancellationToken));
        if (found is not { Sellable: true })
        {
            return (StockAlertOutcome.UnknownVariant, null);
        }

        if (found.Available > 0)
        {
            return (StockAlertOutcome.InStock, null);
        }

        var email = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT email FROM identity.customers WHERE id = @customerId", new { customerId }, cancellationToken: cancellationToken));
        if (string.IsNullOrEmpty(email))
        {
            return (StockAlertOutcome.NeedsEmail, null);
        }

        var pending = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT count(*) FROM inventory.stock_alerts WHERE customer_id = @customerId AND notified_at IS NULL AND variant_id <> @variantId",
            new { customerId, variantId }, cancellationToken: cancellationToken));
        if (pending >= MaxPending)
        {
            return (StockAlertOutcome.TooMany, null);
        }

        var now = clock.UtcNow;
        now = now.AddTicks(-(now.Ticks % 10)); // PostgreSQL keeps microseconds
        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO inventory.stock_alerts (customer_id, variant_id, created_at) VALUES (@customerId, @variantId, @now)
            ON CONFLICT (customer_id, variant_id) DO UPDATE SET created_at = excluded.created_at, notified_at = NULL
            """, new { customerId, variantId, now }, cancellationToken: cancellationToken));
        return (StockAlertOutcome.Created, now);
    }

    private sealed class VariantRow
    {
        public bool Sellable { get; set; }

        public int Available { get; set; }
    }
}
