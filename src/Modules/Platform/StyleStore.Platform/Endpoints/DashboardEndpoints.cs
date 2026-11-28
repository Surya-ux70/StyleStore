using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using StyleStore.Web;

namespace StyleStore.Platform.Endpoints;

public sealed record LowStockItem(Guid VariantId, Guid ProductId, string ProductTitle, string Colour, string Size, string Sku, int Available, int Threshold);

public sealed record LowStockCard(long Count, IReadOnlyList<LowStockItem> Items);

public sealed record JobTypeCount(string Type, long Count);

public sealed record FailedJobsCard(long Count, IReadOnlyList<JobTypeCount> ByType);

public sealed record ProductCounts(long Draft, long Active);

public sealed record PhotoCounts(long Processing, long Failed);

/// <summary>A dashboard card whose data arrives with a later milestone.</summary>
public sealed record ComingSoonCard(string Key, string Title, string Milestone);

/// <summary>Failed jobs are only for admins who can manage them (owners); null for everyone else.</summary>
public sealed record DashboardResult(
    LowStockCard LowStock, FailedJobsCard? FailedJobs, ProductCounts Products, PhotoCounts Photos, IReadOnlyList<ComingSoonCard> ComingSoon);

/// <summary>
/// GET /api/v1/admin/dashboard (any admin; build plan 7.1 dashboard cards). Low-stock variants and failed jobs are real now;
/// today's orders and revenue, orders to pack and returns awaiting inspection arrive with checkout (M5) and fulfilment (M6).
/// Reads other modules' tables in SQL, as the modular monolith allows for reads.
/// </summary>
internal static class DashboardEndpoints
{
    public const int LowStockItems = 8;

    private static readonly ComingSoonCard[] ComingSoon =
    [
        new("orders_today", "Today's orders and revenue", "M5"),
        new("orders_to_pack", "Orders to pack", "M6"),
        new("returns_to_inspect", "Returns awaiting inspection", "M6"),
    ];

    public static void Map(RouteGroupBuilder group) =>
        group.MapGet(string.Empty, async (ClaimsPrincipal user, IAuthorizationService authorization, NpgsqlDataSource dataSource, CancellationToken ct) =>
            {
                await using var conn = await dataSource.OpenConnectionAsync(ct);
                const string Low =
                    """
                      FROM catalog.variants v
                      JOIN catalog.products p ON p.id = v.product_id AND p.status <> 'archived'
                      JOIN catalog.colours c ON c.id = v.colour_id
                      LEFT JOIN inventory.stock s ON s.variant_id = v.id
                     WHERE v.is_active AND coalesce(s.on_hand - s.reserved, 0) <= coalesce(s.low_stock_threshold, 3)
                    """;
                var lowCount = await conn.ExecuteScalarAsync<long>(new CommandDefinition($"SELECT count(*) {Low}", cancellationToken: ct));
                var lowItems = (await conn.QueryAsync<LowStockItem>(new CommandDefinition(
                    $"""
                    SELECT v.id AS VariantId, p.id AS ProductId, p.title AS ProductTitle, c.name AS Colour, v.size AS Size, v.sku AS Sku,
                           coalesce(s.on_hand - s.reserved, 0) AS Available, coalesce(s.low_stock_threshold, 3) AS Threshold
                    {Low}
                     ORDER BY p.status = 'active' DESC, coalesce(s.on_hand - s.reserved, 0), p.title, v.sku
                     LIMIT {LowStockItems}
                    """, cancellationToken: ct))).ToList();

                FailedJobsCard? failed = null;
                if ((await authorization.AuthorizeAsync(user, null, new PermissionRequirement(Permissions.JobsManage))).Succeeded)
                {
                    var byType = (await conn.QueryAsync<JobTypeCount>(new CommandDefinition(
                        "SELECT type AS Type, count(*) AS Count FROM platform.jobs WHERE status = 'failed' GROUP BY type ORDER BY count(*) DESC, type",
                        cancellationToken: ct))).ToList();
                    failed = new FailedJobsCard(byType.Sum(t => t.Count), byType);
                }

                var products = await conn.QuerySingleAsync<ProductCounts>(new CommandDefinition(
                    "SELECT count(*) FILTER (WHERE status = 'draft') AS Draft, count(*) FILTER (WHERE status = 'active') AS Active FROM catalog.products",
                    cancellationToken: ct));
                var photos = await conn.QuerySingleAsync<PhotoCounts>(new CommandDefinition(
                    "SELECT count(*) FILTER (WHERE status = 'processing') AS Processing, count(*) FILTER (WHERE status = 'failed') AS Failed FROM catalog.media",
                    cancellationToken: ct));

                return Results.Ok(new DashboardResult(new LowStockCard(lowCount, lowItems), failed, products, photos, ComingSoon));
            })
            .RequirePermission(Permissions.AnyAdmin)
            .NeverCache();
}
