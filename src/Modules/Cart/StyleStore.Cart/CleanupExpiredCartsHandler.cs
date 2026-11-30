using Dapper;
using Microsoft.Extensions.Logging;
using Npgsql;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Cart;

/// <summary>CleanupExpiredCarts (LLD section 15, daily): deletes bags past their expiry (30 days for guests, 180 for customers since the last change).</summary>
public sealed class CleanupExpiredCartsHandler(NpgsqlDataSource dataSource, IClock clock, ILogger<CleanupExpiredCartsHandler> logger) : IJobHandler
{
    public const string Type = "CleanupExpiredCarts";

    public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        var deleted = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM cart.carts WHERE expires_at < @now", new { now = clock.UtcNow }, cancellationToken: cancellationToken));
        if (deleted > 0)
        {
            logger.LogInformation("Deleted {Count} expired bags", deleted);
        }
    }
}
