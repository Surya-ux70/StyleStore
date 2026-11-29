using System.Text.RegularExpressions;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using StyleStore.Persistence;
using StyleStore.SharedKernel;
using StyleStore.SharedKernel.Email;

namespace StyleStore.Inventory.Alerts;

/// <summary>
/// NotifyBackInStock (LLD section 15): emails customers whose "notify me" size can be bought again and marks their alerts
/// sent, in one transaction with the queued emails. The LLD starts it on each stock increase; here it runs every minute and
/// looks for alerts on variants with stock to sell, which also catches stock freed by expired reservations (M5) and
/// restocked returns (M6) without every stock writer having to remember it. Alerts whose customer has no email wait.
/// </summary>
public sealed partial class NotifyBackInStockHandler(
    CommerceDbContext db, NpgsqlDataSource dataSource, IOutbox outbox, IClock clock, IConfiguration configuration) : IJobHandler
{
    public const string Type = "NotifyBackInStock";
    public const int BatchSize = 200;
    public const int MaxBatches = 10;

    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private string BaseUrl => (configuration["App:StoreBaseUrl"] ?? "http://localhost:3000").TrimEnd('/');

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();

    /// <summary>"Sky Blue" → "sky-blue": the colour parameter of a product URL (/products/oxford-shirt?colour=navy).</summary>
    public static string ColourKey(string name) => NotSlug().Replace(name.ToLowerInvariant(), "-").Trim('-');

    public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        for (var batch = 0; batch < MaxBatches; batch++)
        {
            if (await SendBatchAsync(cancellationToken) < BatchSize)
            {
                return;
            }
        }
    }

    private async Task<int> SendBatchAsync(CancellationToken cancellationToken)
    {
        List<Due> due;
        await using (var conn = await dataSource.OpenConnectionAsync(cancellationToken))
        {
            due = (await conn.QueryAsync<Due>(new CommandDefinition(
                """
                SELECT a.customer_id AS CustomerId, a.variant_id AS VariantId, c.email AS Email, c.name AS CustomerName,
                       p.title AS Title, p.slug AS Slug, col.name AS Colour, v.size AS Size
                  FROM inventory.stock_alerts a
                  JOIN inventory.stock s ON s.variant_id = a.variant_id AND s.on_hand - s.reserved > 0
                  JOIN catalog.variants v ON v.id = a.variant_id AND v.is_active
                  JOIN catalog.products p ON p.id = v.product_id AND p.status = 'active'
                  JOIN catalog.colours col ON col.id = v.colour_id
                  JOIN identity.customers c ON c.id = a.customer_id AND c.email IS NOT NULL
                 WHERE a.notified_at IS NULL
                 ORDER BY a.created_at
                 LIMIT @take
                """, new { take = BatchSize }, cancellationToken: cancellationToken))).ToList();
        }

        if (due.Count == 0)
        {
            return 0;
        }

        var now = clock.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var customers = due.Select(d => d.CustomerId).ToArray();
        var variants = due.Select(d => d.VariantId).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE inventory.stock_alerts a SET notified_at = {now}
              FROM unnest({customers}, {variants}) AS d(customer_id, variant_id)
             WHERE a.customer_id = d.customer_id AND a.variant_id = d.variant_id AND a.notified_at IS NULL
            """,
            cancellationToken);
        foreach (var alert in due)
        {
            outbox.Enqueue(EmailOutbox.EventType, Email(alert));
        }

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return due.Count;
    }

    private EmailMessage Email(Due alert) => new(
        alert.Email,
        $"Back in stock: {alert.Title}",
        $"""
        {(string.IsNullOrWhiteSpace(alert.CustomerName) ? "Hello" : $"Hello {alert.CustomerName}")},

        Good news: {alert.Title} in {alert.Colour}, size {alert.Size}, is back in stock.

        Get it before it sells out again:
        {BaseUrl}/products/{alert.Slug}?colour={ColourKey(alert.Colour)}

        You asked us to tell you when it was back. We send this once; ask again on the product page if you miss it.
        """);

    private sealed class Due
    {
        public Guid CustomerId { get; set; }

        public Guid VariantId { get; set; }

        public string Email { get; set; } = "";

        public string? CustomerName { get; set; }

        public string Title { get; set; } = "";

        public string Slug { get; set; } = "";

        public string Colour { get; set; } = "";

        public string Size { get; set; } = "";
    }
}
