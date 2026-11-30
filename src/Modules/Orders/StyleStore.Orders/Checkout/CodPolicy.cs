using Microsoft.EntityFrameworkCore;
using StyleStore.Orders.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Orders.Checkout;

/// <summary>The COD policy's answer: allow, allow with confirmation, or deny with a reason the shopper reads (prepaid suggested).</summary>
public sealed record CodDecision(bool Allowed, bool RequiresConfirmation, long FeeMinor, string? Reason)
{
    public static CodDecision Deny(string reason) => new(false, false, 0, reason);
}

/// <summary>
/// RuleBasedCodPolicy (LLD sections 5 and 9, Build Plan M5 "COD rules engine"), using the owner's rules from the settings page:
/// COD switched on, the pincode allows it, the order is within the COD limit, the customer has not refused too many COD
/// parcels and has not hit today's COD order limit. Big orders and first COD orders can be held for confirmation.
/// </summary>
public sealed class CodPolicy(IStoreSettings settings, CommerceDbContext db, IClock clock)
{
    /// <summary>India's time zone, for "per day" (IST has no daylight saving).</summary>
    private static readonly TimeSpan Ist = TimeSpan.FromMinutes(330);

    /// <param name="orderTotalMinor">The order total after discounts and delivery, before any COD fee.</param>
    public async Task<CodDecision> EvaluateAsync(Guid customerId, long orderTotalMinor, bool pincodeAllowsCod, CancellationToken cancellationToken = default)
    {
        var rules = await settings.GetAsync(CodSettings.Key, CodSettings.Default, cancellationToken);
        if (!rules.Enabled)
        {
            return CodDecision.Deny("Cash on delivery isn't available right now. Please pay online.");
        }

        if (!pincodeAllowsCod)
        {
            return CodDecision.Deny("Cash on delivery isn't available for this pincode. Please pay online.");
        }

        if (orderTotalMinor > rules.MaxOrderMinor)
        {
            return CodDecision.Deny($"Cash on delivery is available on orders up to {RupeeText.Format(rules.MaxOrderMinor)}. Please pay online.");
        }

        var codOrders = db.Set<Order>().Where(o => o.CustomerId == customerId && o.PaymentMethod == PaymentMethods.Cod);
        var refused = await codOrders.CountAsync(o => o.Status == OrderStatuses.RtoInitiated || o.Status == OrderStatuses.RtoDelivered, cancellationToken);
        if (refused >= rules.MaxRefusedDeliveries)
        {
            return CodDecision.Deny("Cash on delivery isn't available on your account. Please pay online.");
        }

        var istNow = clock.UtcNow.ToOffset(Ist);
        var startOfDay = new DateTimeOffset(istNow.Date, Ist).ToUniversalTime(); // timestamptz parameters must be UTC
        var today = await codOrders.CountAsync(o => o.PlacedAt >= startOfDay, cancellationToken);
        if (today >= rules.MaxOrdersPerPhonePerDay)
        {
            return CodDecision.Deny("You've reached today's limit for cash on delivery orders. Please pay online.");
        }

        var firstCodOrder = rules.ConfirmFirstOrder
            && !await codOrders.AnyAsync(o => o.Status != OrderStatuses.Cancelled && o.Status != OrderStatuses.AwaitingConfirmation, cancellationToken);
        var confirm = firstCodOrder || (rules.ConfirmAboveMinor is { } above && orderTotalMinor > above);
        return new CodDecision(true, confirm, rules.FeeMinor, null);
    }
}
