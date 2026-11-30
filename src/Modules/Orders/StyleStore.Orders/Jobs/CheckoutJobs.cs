using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StyleStore.Orders.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Orders.Jobs;

/// <summary>
/// ReleaseExpiredReservations (LLD section 15, every minute): open checkout sessions past their 15 minutes give their stock
/// back and become expired. Each session is locked (SKIP LOCKED) so a session being finalised right now is left alone.
/// </summary>
public sealed class ReleaseExpiredReservationsHandler(CommerceDbContext db, IStockReservations stock, IClock clock, ILogger<ReleaseExpiredReservationsHandler> logger) : IJobHandler
{
    public const string Type = "ReleaseExpiredReservations";
    public const int BatchSize = 200;

    public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var released = 0;
        var due = await db.Set<CheckoutSession>().AsNoTracking()
            .Where(s => s.Status == SessionStatuses.Open && s.ExpiresAt < now).OrderBy(s => s.ExpiresAt).Select(s => s.Id).Take(BatchSize).ToListAsync(cancellationToken);
        foreach (var id in due)
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var locked = await db.Database.SqlQuery<Guid>(
                $"SELECT id AS \"Value\" FROM orders.checkout_sessions WHERE id = {id} AND status = 'open' AND expires_at < {now} FOR UPDATE SKIP LOCKED")
                .ToListAsync(cancellationToken);
            if (locked.Count == 0)
            {
                continue;
            }

            await stock.ReleaseAsync(id, cancellationToken);
            await db.Set<CheckoutSession>().Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SessionStatuses.Expired), cancellationToken);
            await tx.CommitAsync(cancellationToken);
            released++;
        }

        if (released > 0)
        {
            logger.LogInformation("Released the stock of {Count} expired checkout sessions", released);
        }
    }
}

/// <summary>
/// ReconcilePayments (LLD section 15, every 15 minutes): payments still "created" after 10 minutes are checked at Razorpay.
/// A captured one queues FinalizeCheckout, which creates the order (or refunds if the stock is gone): this catches shoppers
/// whose browser closed after paying when the webhook did not arrive.
/// </summary>
public sealed class ReconcilePaymentsHandler(IPaymentLedger ledger, IPaymentGateway gateway, IJobQueue jobs, IClock clock, ILogger<ReconcilePaymentsHandler> logger) : IJobHandler
{
    public const string Type = "ReconcilePayments";
    public static readonly TimeSpan OlderThan = TimeSpan.FromMinutes(10);

    public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        var pending = await ledger.PendingAsync(clock.UtcNow - OlderThan, 100, cancellationToken);
        foreach (var payment in pending)
        {
            var attempts = await gateway.GetOrderPaymentsAsync(payment.ProviderOrderId!, cancellationToken);
            var captured = attempts.FirstOrDefault(p => p.Status == "captured" && p.AmountMinor == payment.AmountMinor);
            if (captured is not null)
            {
                logger.LogWarning("Payment {PaymentId} for checkout {SessionId} was captured without a confirm call; finalising", captured.PaymentId, payment.CheckoutSessionId);
                await jobs.EnqueueAsync(SharedJobs.FinalizeCheckout, new { sessionId = payment.CheckoutSessionId, providerPaymentId = captured.PaymentId },
                    new JobOptions(SharedJobs.FinalizeDedupeKey(payment.CheckoutSessionId), MaxAttempts: 10), cancellationToken);
            }
            else if (attempts.Count > 0 && attempts.All(p => p.Status == "failed"))
            {
                await ledger.MarkFailedAsync(payment.Id, attempts[^1].PaymentId, cancellationToken);
            }
        }
    }
}

/// <summary>
/// CancelUnconfirmedCod (LLD sections 9 and 15, every 15 minutes): COD orders still awaiting the customer's confirmation 24
/// hours after they were placed are cancelled and their stock goes back on the shelf.
/// </summary>
public sealed class CancelUnconfirmedCodHandler(CommerceDbContext db, IStockWriter stock, IOutbox outbox, IClock clock, ILogger<CancelUnconfirmedCodHandler> logger) : IJobHandler
{
    public const string Type = "CancelUnconfirmedCod";
    public static readonly TimeSpan WaitFor = TimeSpan.FromHours(24);

    public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var due = await db.Set<Order>().AsNoTracking()
            .Where(o => o.Status == OrderStatuses.AwaitingConfirmation && o.PlacedAt < now - WaitFor).Select(o => o.Id).Take(100).ToListAsync(cancellationToken);
        foreach (var orderId in due)
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var changed = await db.Set<Order>().Where(o => o.Id == orderId && o.Status == OrderStatuses.AwaitingConfirmation)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatuses.Cancelled).SetProperty(o => o.Version, o => o.Version + 1), cancellationToken);
            if (changed == 0)
            {
                continue;
            }

            var items = await db.Set<OrderItem>().AsNoTracking().Where(i => i.OrderId == orderId).ToListAsync(cancellationToken);
            foreach (var item in items)
            {
                await stock.AdjustAsync(item.VariantId, item.Quantity, "cancel", orderId, cancellationToken);
            }

            db.Add(new OrderEvent
            {
                OrderId = orderId,
                FromStatus = OrderStatuses.AwaitingConfirmation,
                ToStatus = OrderStatuses.Cancelled,
                Actor = "system",
                Note = "Not confirmed within 24 hours",
                CreatedAt = now,
            });
            outbox.Enqueue("OrderCancelled", new { orderId, reason = "unconfirmed_cod" });
            foreach (var productId in items.Select(i => i.ProductId).Distinct())
            {
                outbox.Enqueue(SharedEvents.ProductChanged, new { productId });
            }

            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            logger.LogInformation("Cancelled unconfirmed COD order {OrderId}", orderId);
        }
    }
}
