using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StyleStore.Orders.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Orders.Checkout;

public enum FinalizeOutcome
{
    /// <summary>The order was created now.</summary>
    Created,

    /// <summary>The order already existed (the confirm call and the webhook both arrived); nothing changed.</summary>
    AlreadyDone,

    /// <summary>Prepaid, but the provider does not report a captured payment of the right amount yet.</summary>
    NotPaid,

    /// <summary>The hold had run out and the stock is gone. COD: nothing to do. Prepaid: the payment was refunded.</summary>
    Expired,

    NotFound,
}

public sealed record FinalizeResult(FinalizeOutcome Outcome, string? OrderNumber = null, string? Status = null, bool Refunded = false);

/// <summary>
/// FinalizeCheckout (LLD sections 9 and 15), in one transaction with the session row locked: creates the order and its items
/// from the session's snapshot, turns the stock hold into a sale, empties the bought lines from the bag, counts the coupon,
/// marks the payment captured, records the first order event and queues OrderPlaced. orders.checkout_session_id is unique,
/// so whichever of the confirm call and the webhook comes second does nothing. A hold that ran out is taken again when the
/// stock is still there; otherwise a prepaid payment is refunded in full.
/// </summary>
public sealed class FinalizeCheckout(
    CommerceDbContext db,
    OrderNumbers numbers,
    IStockReservations stock,
    ICheckoutCart carts,
    IPricingEngine pricing,
    IPaymentGateway gateway,
    IPaymentLedger ledger,
    IOutbox outbox,
    IClock clock,
    ILogger<FinalizeCheckout> logger)
{
    public const string OrderPlacedEvent = "OrderPlaced";
    public const string CheckoutRefundedEvent = "CheckoutRefunded";

    /// <param name="providerPaymentId">The Razorpay payment id from the widget or the webhook; looked up at Razorpay when null.</param>
    /// <param name="actor">"customer", "razorpay" or "system", for the order event.</param>
    public async Task<FinalizeResult> RunAsync(Guid sessionId, string? providerPaymentId, string actor, CancellationToken cancellationToken = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var session = await db.Set<CheckoutSession>()
            .FromSqlInterpolated($"SELECT * FROM orders.checkout_sessions WHERE id = {sessionId} FOR UPDATE")
            .AsTracking().SingleOrDefaultAsync(cancellationToken);
        if (session is null)
        {
            return new FinalizeResult(FinalizeOutcome.NotFound);
        }

        var existing = await db.Set<Order>().AsNoTracking().Where(o => o.CheckoutSessionId == sessionId).Select(o => new { o.Number, o.Status }).FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            return new FinalizeResult(FinalizeOutcome.AlreadyDone, existing.Number, existing.Status);
        }

        var lines = JsonSerializer.Deserialize<List<SessionLine>>(session.LinesJson, CheckoutService.Json)!;
        var totals = JsonSerializer.Deserialize<CheckoutTotals>(session.TotalsJson, CheckoutService.Json)!;
        PaymentRecord? payment = null;
        GatewayPayment? paid = null;
        if (session.PaymentMethod == PaymentMethods.Prepaid)
        {
            payment = await ledger.FindBySessionAsync(sessionId, cancellationToken);
            paid = payment?.ProviderOrderId is { } providerOrder ? await CapturedPaymentAsync(providerOrder, providerPaymentId, payment.AmountMinor, cancellationToken) : null;
            if (payment is null || paid is null)
            {
                return new FinalizeResult(FinalizeOutcome.NotPaid);
            }
        }

        var now = clock.UtcNow;
        if (session.Status != SessionStatuses.Open)
        {
            // The hold was given back (expired or replaced). Take the stock again if it is still there.
            var missing = session.Status is SessionStatuses.Expired or SessionStatuses.Failed
                ? await stock.ReserveAsync(sessionId, lines.Select(l => (l.VariantId, l.Quantity)).ToList(), now + CheckoutService.HoldFor, cancellationToken)
                : lines[0].VariantId;
            if (missing is not null)
            {
                await tx.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                if (payment is not null && paid is not null)
                {
                    await RefundAsync(session, payment, paid, cancellationToken);
                    return new FinalizeResult(FinalizeOutcome.Expired, Refunded: true);
                }

                return new FinalizeResult(FinalizeOutcome.Expired);
            }
        }

        var status = session.PaymentMethod == PaymentMethods.Cod && session.RequiresConfirmation ? OrderStatuses.AwaitingConfirmation : OrderStatuses.Confirmed;
        var order = new Order
        {
            Id = Guid.NewGuid(),
            Number = await numbers.NextAsync(cancellationToken),
            CustomerId = session.CustomerId,
            Status = status,
            PaymentMethod = session.PaymentMethod,
            SubtotalMinor = totals.SubtotalMinor,
            DiscountMinor = totals.DiscountMinor,
            ShippingMinor = totals.ShippingMinor,
            CodFeeMinor = totals.CodFeeMinor,
            TaxMinor = totals.TaxMinor,
            TotalMinor = totals.TotalMinor,
            ShippingAddressJson = session.AddressJson,
            CouponCode = totals.CouponCode,
            CheckoutSessionId = session.Id,
            PlacedAt = now,
        };
        db.Add(order);
        db.AddRange(lines.Select(l => new OrderItem
        {
            Id = Guid.NewGuid(),
            OrderId = order.Id,
            VariantId = l.VariantId,
            ProductId = l.ProductId,
            Sku = l.Sku,
            Title = l.Title,
            Colour = l.Colour,
            Size = l.Size,
            HsnCode = l.HsnCode,
            UnitPriceMinor = l.UnitPriceMinor,
            Quantity = l.Quantity,
            DiscountMinor = l.DiscountMinor,
            TaxRate = l.TaxRate,
            TaxMinor = l.TaxMinor,
        }));
        db.Add(new OrderEvent { OrderId = order.Id, FromStatus = null, ToStatus = status, Actor = actor, CreatedAt = now });
        session.Status = SessionStatuses.Completed;
        await db.SaveChangesAsync(cancellationToken);

        await stock.CommitAsync(sessionId, cancellationToken);
        await carts.RemovePurchasedAsync(session.CartId, lines.Select(l => (l.VariantId, l.Quantity)).ToList(), cancellationToken);
        if (totals.CouponCode is { } code)
        {
            await pricing.RedeemAsync(code, session.CustomerId, order.Id, totals.DiscountMinor, cancellationToken);
        }

        if (payment is not null && paid is not null)
        {
            await ledger.MarkCapturedAsync(payment.Id, paid.PaymentId, paid.Method, order.Id, cancellationToken);
        }

        outbox.Enqueue(OrderPlacedEvent, new { orderId = order.Id, number = order.Number });
        foreach (var productId in lines.Select(l => l.ProductId).Distinct())
        {
            outbox.Enqueue(SharedEvents.ProductChanged, new { productId });
        }

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        logger.LogInformation("Order {Number} placed from checkout session {SessionId} ({Method})", order.Number, sessionId, session.PaymentMethod);
        return new FinalizeResult(FinalizeOutcome.Created, order.Number, status);
    }

    /// <summary>The captured payment for the provider order: the given payment id, or any captured payment on the order.</summary>
    private async Task<GatewayPayment?> CapturedPaymentAsync(string providerOrderId, string? providerPaymentId, long amountMinor, CancellationToken cancellationToken)
    {
        var candidates = providerPaymentId is not null
            ? new List<GatewayPayment?> { await gateway.GetPaymentAsync(providerPaymentId, cancellationToken) }
            : (await gateway.GetOrderPaymentsAsync(providerOrderId, cancellationToken)).Cast<GatewayPayment?>().ToList();
        return candidates.FirstOrDefault(p => p is not null && p.Status == "captured" && p.OrderId == providerOrderId && p.AmountMinor == amountMinor);
    }

    /// <summary>Paid after the stock was gone: a full refund and an apology (LLD section 9 failure cases). Safe to repeat.</summary>
    private async Task RefundAsync(CheckoutSession session, PaymentRecord payment, GatewayPayment paid, CancellationToken cancellationToken)
    {
        if (payment.Status is "refunded" or "partially_refunded")
        {
            return;
        }

        await ledger.MarkCapturedAsync(payment.Id, paid.PaymentId, paid.Method, null, cancellationToken);
        var refundId = await gateway.RefundAsync(paid.PaymentId, payment.AmountMinor, session.Id.ToString("N"), cancellationToken);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await ledger.RecordRefundAsync(payment.Id, payment.AmountMinor, refundId, "pending", cancellationToken);
        await db.Set<CheckoutSession>().Where(s => s.Id == session.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SessionStatuses.Expired), cancellationToken);
        outbox.Enqueue(CheckoutRefundedEvent, new { sessionId = session.Id, customerId = session.CustomerId, amountMinor = payment.AmountMinor });
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        logger.LogWarning("Checkout session {SessionId} was paid after its stock was gone; refunded {Amount} paise", session.Id, payment.AmountMinor);
    }
}
