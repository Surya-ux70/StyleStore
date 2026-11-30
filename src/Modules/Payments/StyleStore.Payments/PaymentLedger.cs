using Microsoft.EntityFrameworkCore;
using StyleStore.Payments.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Payments;

/// <summary><see cref="IPaymentLedger"/> over payments.payments and payments.refunds, on the request's context and transaction.</summary>
public sealed class PaymentLedger(CommerceDbContext db, IClock clock) : IPaymentLedger
{
    public async Task<PaymentRecord> CreateAsync(Guid checkoutSessionId, string providerOrderId, long amountMinor, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            CheckoutSessionId = checkoutSessionId,
            ProviderOrderId = providerOrderId,
            AmountMinor = amountMinor,
            Status = PaymentStatuses.Created,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Add(payment);
        await db.SaveChangesAsync(cancellationToken);
        return Record(payment);
    }

    public async Task<PaymentRecord?> FindBySessionAsync(Guid checkoutSessionId, CancellationToken cancellationToken = default) =>
        await db.Set<Payment>().AsNoTracking().Where(p => p.CheckoutSessionId == checkoutSessionId).OrderByDescending(p => p.CreatedAt).FirstOrDefaultAsync(cancellationToken) is { } p
            ? Record(p)
            : null;

    public async Task<PaymentRecord?> FindByProviderOrderAsync(string providerOrderId, CancellationToken cancellationToken = default) =>
        await db.Set<Payment>().AsNoTracking().FirstOrDefaultAsync(p => p.ProviderOrderId == providerOrderId, cancellationToken) is { } p ? Record(p) : null;

    public Task MarkCapturedAsync(Guid paymentId, string providerPaymentId, string? method, Guid? orderId, CancellationToken cancellationToken = default) =>
        db.Set<Payment>().Where(p => p.Id == paymentId && (p.Status != PaymentStatuses.Captured || p.OrderId == null))
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Status, p => p.Status == PaymentStatuses.Refunded || p.Status == PaymentStatuses.PartiallyRefunded ? p.Status : PaymentStatuses.Captured)
                .SetProperty(p => p.ProviderPaymentId, providerPaymentId)
                .SetProperty(p => p.Method, p => method ?? p.Method)
                .SetProperty(p => p.OrderId, p => orderId ?? p.OrderId)
                .SetProperty(p => p.UpdatedAt, clock.UtcNow), cancellationToken);

    public Task MarkFailedAsync(Guid paymentId, string? providerPaymentId, CancellationToken cancellationToken = default) =>
        db.Set<Payment>().Where(p => p.Id == paymentId && (p.Status == PaymentStatuses.Created || p.Status == PaymentStatuses.Failed))
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, PaymentStatuses.Failed).SetProperty(p => p.UpdatedAt, clock.UtcNow), cancellationToken);

    public async Task RecordRefundAsync(Guid paymentId, long amountMinor, string providerRefundId, string status, CancellationToken cancellationToken = default)
    {
        var existing = await db.Set<Refund>().FirstOrDefaultAsync(r => r.ProviderRefundId == providerRefundId, cancellationToken);
        if (existing is null)
        {
            db.Add(new Refund { Id = Guid.NewGuid(), PaymentId = paymentId, AmountMinor = amountMinor, ProviderRefundId = providerRefundId, Status = status, CreatedAt = clock.UtcNow });
        }
        else
        {
            existing.Status = status;
        }

        await db.SaveChangesAsync(cancellationToken);
        var payment = await db.Set<Payment>().AsNoTracking().FirstAsync(p => p.Id == paymentId, cancellationToken);
        var refunded = await db.Set<Refund>().Where(r => r.PaymentId == paymentId && r.Status != "failed").SumAsync(r => r.AmountMinor, cancellationToken);
        var next = refunded >= payment.AmountMinor ? PaymentStatuses.Refunded : refunded > 0 ? PaymentStatuses.PartiallyRefunded : payment.Status;
        await db.Set<Payment>().Where(p => p.Id == paymentId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, next).SetProperty(p => p.UpdatedAt, clock.UtcNow), cancellationToken);
    }

    public async Task<IReadOnlyList<PaymentRecord>> PendingAsync(DateTimeOffset createdBefore, int limit, CancellationToken cancellationToken = default) =>
        (await db.Set<Payment>().AsNoTracking().Where(p => p.Status == PaymentStatuses.Created && p.CreatedAt < createdBefore)
            .OrderBy(p => p.CreatedAt).Take(limit).ToListAsync(cancellationToken)).Select(Record).ToList();

    private static PaymentRecord Record(Payment p) => new(p.Id, p.CheckoutSessionId, p.OrderId, p.ProviderOrderId, p.ProviderPaymentId, p.AmountMinor, p.Status);
}
