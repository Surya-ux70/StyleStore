using Microsoft.EntityFrameworkCore;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Inventory;

/// <summary>
/// Reserve, commit and release (LLD section 11) as single conditional UPDATEs on the caller's transaction, so two shoppers
/// can never take the last unit. Movements record each step: for reserve and release the delta is the change in units
/// available to sell; for a sale it is the change in units on hand.
/// </summary>
public sealed class StockReservations(CommerceDbContext db, IClock clock) : IStockReservations
{
    public async Task<Guid?> ReserveAsync(Guid checkoutSessionId, IReadOnlyList<(Guid VariantId, int Quantity)> lines, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        // Ascending variant order: two checkouts holding the same items lock them in the same order and cannot deadlock.
        foreach (var (variantId, quantity) in lines.OrderBy(l => l.VariantId))
        {
            var reserved = await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE inventory.stock SET reserved = reserved + {quantity}, version = version + 1
                 WHERE variant_id = {variantId} AND on_hand - reserved >= {quantity}
                """, cancellationToken);
            if (reserved == 0)
            {
                return variantId;
            }

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO inventory.reservations (id, variant_id, quantity, checkout_session_id, expires_at, status)
                VALUES ({Guid.NewGuid()}, {variantId}, {quantity}, {checkoutSessionId}, {expiresAt}, 'active');
                INSERT INTO inventory.movements (variant_id, delta, reason, ref_id, created_at) VALUES ({variantId}, {-quantity}, 'reserve', {checkoutSessionId}, {now});
                """, cancellationToken);
        }

        return null;
    }

    public Task CommitAsync(Guid checkoutSessionId, CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            WITH done AS (
              UPDATE inventory.reservations SET status = 'committed'
               WHERE checkout_session_id = {checkoutSessionId} AND status = 'active'
              RETURNING variant_id, quantity),
            sold AS (
              UPDATE inventory.stock s SET on_hand = s.on_hand - d.quantity, reserved = s.reserved - d.quantity, version = s.version + 1
                FROM done d WHERE s.variant_id = d.variant_id
              RETURNING s.variant_id)
            INSERT INTO inventory.movements (variant_id, delta, reason, ref_id, created_at)
            SELECT variant_id, -quantity, 'sale', {checkoutSessionId}, {clock.UtcNow} FROM done
            """, cancellationToken);

    public Task ReleaseAsync(Guid checkoutSessionId, CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            WITH gone AS (
              UPDATE inventory.reservations SET status = 'released'
               WHERE checkout_session_id = {checkoutSessionId} AND status = 'active'
              RETURNING variant_id, quantity),
            back AS (
              UPDATE inventory.stock s SET reserved = GREATEST(s.reserved - g.quantity, 0), version = s.version + 1
                FROM gone g WHERE s.variant_id = g.variant_id
              RETURNING s.variant_id)
            INSERT INTO inventory.movements (variant_id, delta, reason, ref_id, created_at)
            SELECT variant_id, quantity, 'release', {checkoutSessionId}, {clock.UtcNow} FROM gone
            """, cancellationToken);
}
