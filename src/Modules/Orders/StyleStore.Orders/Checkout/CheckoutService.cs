using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StyleStore.Orders.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;
using StyleStore.Web;

namespace StyleStore.Orders.Checkout;

/// <summary>Settings for the checkout widget (Razorpay__MerchantName is shared with the gateway settings).</summary>
public sealed class CheckoutOptions
{
    public string MerchantName { get; set; } = "StyleStore";
}

/// <summary>
/// POST /checkout/sessions (LLD section 9): re-prices the bag on the server, checks the pincode and the COD policy, works out
/// GST per line, reserves stock for 15 minutes with the conditional UPDATE from LLD section 11, and for prepaid creates the
/// Razorpay order. Prices never come from the browser; a total that changed since the shopper looked is PRICE_CHANGED.
/// </summary>
public sealed class CheckoutService(
    CommerceDbContext db,
    ICheckoutCart carts,
    ICustomerDirectory customers,
    IDeliveryCheck delivery,
    IPricingEngine pricing,
    ITaxCalculator tax,
    IStockReservations stock,
    IPaymentGateway gateway,
    IPaymentLedger ledger,
    CodPolicy codPolicy,
    IClock clock,
    IOptions<CheckoutOptions> options,
    ILogger<CheckoutService> logger)
{
    public static readonly TimeSpan HoldFor = TimeSpan.FromMinutes(15);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<CheckoutAnswer> StartAsync(Guid customerId, StartCheckoutRequest? request, CancellationToken cancellationToken = default)
    {
        var method = request?.PaymentMethod?.Trim().ToLowerInvariant();
        if (method is not (PaymentMethods.Prepaid or PaymentMethods.Cod))
        {
            return Invalid("paymentMethod", "Choose how you want to pay.");
        }

        if (request!.AddressId is not { } addressId)
        {
            return Invalid("addressId", "Choose a delivery address.");
        }

        var cart = await carts.LoadAsync(customerId, cancellationToken);
        if (cart is null || cart.Lines.Count == 0)
        {
            return Invalid("cart", "Your bag is empty.", "Your bag is empty");
        }

        if (cart.Lines.FirstOrDefault(l => l.Problem is not null) is { } problem)
        {
            var what = problem.Problem == "sold_out" ? "just sold out" : problem.Problem == "only_left" ? "has fewer left than you chose" : "is no longer available";
            return Problem(409, ApiErrorCodes.OutOfStock, $"{problem.Title} ({problem.Size}) {what}. Update your bag to continue.",
                new() { ["variantId"] = problem.VariantId });
        }

        var address = await customers.FindAddressAsync(customerId, addressId, cancellationToken);
        if (address is null)
        {
            return Invalid("addressId", "Choose a delivery address.");
        }

        var contact = await customers.GetContactAsync(customerId, cancellationToken);
        var answer = await delivery.CheckAsync(address.Pincode, cancellationToken);
        if (answer is null)
        {
            return Problem(503, ApiErrorCodes.ShippingUnavailable, "We couldn't check delivery to this pincode. Try again in a minute.", retryable: true);
        }

        if (!answer.Serviceable)
        {
            return Problem(400, ApiErrorCodes.PincodeNotServiceable, $"We don't deliver to {address.Pincode} yet.");
        }

        var price = await pricing.PriceAsync(
            new PriceRequest(cart.Lines.Select(l => new PriceLine(l.VariantId, l.Quantity, l.UnitPriceMinor)).ToList(), cart.CouponCode, customerId),
            cancellationToken);
        if (price.Coupon is { Valid: false } refused)
        {
            return Problem(400, ApiErrorCodes.CouponInvalid, $"{refused.Code}: {refused.Error}. Remove it from your bag to continue.");
        }

        var codFee = 0L;
        var requiresConfirmation = false;
        if (method == PaymentMethods.Cod)
        {
            var decision = await codPolicy.EvaluateAsync(customerId, price.TotalMinor, answer.Cod, cancellationToken);
            if (!decision.Allowed)
            {
                return Problem(400, ApiErrorCodes.CodNotAvailable, decision.Reason!);
            }

            (codFee, requiresConfirmation) = (decision.FeeMinor, decision.RequiresConfirmation);
        }

        var lines = cart.Lines.Select((l, i) =>
        {
            var gross = l.UnitPriceMinor * l.Quantity;
            var discount = price.LineDiscounts[i].DiscountMinor;
            var lineTax = tax.Calculate(l.HsnCode, gross - discount, l.Quantity);
            return new SessionLine(
                l.VariantId, l.ProductId, l.Title, l.Colour, l.Size, l.Sku, l.HsnCode, l.Quantity, l.UnitPriceMinor, l.CompareAtMinor, discount,
                lineTax.Rate, lineTax.TaxMinor, gross - discount);
        }).ToList();
        var totals = new CheckoutTotals(
            lines.Sum(l => (l.CompareAtMinor ?? l.UnitPriceMinor) * l.Quantity), price.SubtotalMinor, price.DiscountMinor, price.ShippingMinor, codFee,
            lines.Sum(l => l.TaxMinor), price.TotalMinor + codFee, price.Coupon is { Valid: true, DiscountMinor: > 0 } or { Valid: true, FreeShipping: true } ? price.Coupon.Code : null);

        if (request.ExpectedTotalMinor is { } expected && expected != totals.TotalMinor)
        {
            return Problem(409, ApiErrorCodes.PriceChanged, $"Your total is now {RupeeText.Format(totals.TotalMinor)}. Please check and place the order again.",
                new() { ["totals"] = totals });
        }

        var now = clock.UtcNow;
        var session = new CheckoutSession
        {
            Id = Guid.NewGuid(),
            CustomerId = customerId,
            CartId = cart.CartId,
            LinesJson = JsonSerializer.Serialize(lines, Json),
            TotalsJson = JsonSerializer.Serialize(totals, Json),
            AddressJson = JsonSerializer.Serialize(address, Json),
            PaymentMethod = method,
            Status = SessionStatuses.Open,
            ExpiresAt = now + HoldFor,
            CouponCode = totals.CouponCode,
            RequiresConfirmation = requiresConfirmation,
            CreatedAt = now,
        };

        await using (var tx = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // A shopper who comes back (or opens checkout twice) gets a fresh hold; their older holds are given back first.
            await ExpireOpenSessionsAsync(customerId, cancellationToken);
            db.Add(session);
            await db.SaveChangesAsync(cancellationToken);
            var missing = await stock.ReserveAsync(session.Id, lines.Select(l => (l.VariantId, l.Quantity)).ToList(), session.ExpiresAt, cancellationToken);
            if (missing is { } variantId)
            {
                await tx.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                var line = lines.First(l => l.VariantId == variantId);
                return Problem(409, ApiErrorCodes.OutOfStock, $"{line.Title} ({line.Size}) just sold out. Update your bag to continue.", new() { ["variantId"] = variantId });
            }

            await tx.CommitAsync(cancellationToken);
        }

        RazorpayCheckout? razorpay = null;
        if (method == PaymentMethods.Prepaid)
        {
            try
            {
                var order = await gateway.CreateOrderAsync(totals.TotalMinor, session.Id.ToString("N"), cancellationToken);
                await ledger.CreateAsync(session.Id, order.OrderId, totals.TotalMinor, cancellationToken);
                razorpay = new RazorpayCheckout(
                    gateway.KeyId, order.OrderId, totals.TotalMinor, "INR", options.Value.MerchantName,
                    new RazorpayPrefill(contact?.Name ?? address.Name, contact?.Phone ?? address.Phone, contact?.Email));
            }
            catch (PaymentGatewayException ex)
            {
                logger.LogWarning(ex, "Razorpay order could not be created for checkout session {SessionId}", session.Id);
                await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
                await stock.ReleaseAsync(session.Id, cancellationToken);
                await db.Set<CheckoutSession>().Where(s => s.Id == session.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SessionStatuses.Failed), cancellationToken);
                await tx.CommitAsync(cancellationToken);
                return Problem(503, ApiErrorCodes.PaymentUnavailable, "Online payment isn't available right now. Try again in a minute, or choose cash on delivery.", retryable: true);
            }
        }

        return new CheckoutAnswer(201, new CheckoutSessionResponse(
            session.Id, session.ExpiresAt, method, totals, lines, answer.EtaFrom, answer.EtaTo, requiresConfirmation, razorpay));
    }

    /// <summary>Gives back the stock of the customer's open sessions and marks them expired.</summary>
    private async Task ExpireOpenSessionsAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var open = await db.Set<CheckoutSession>().Where(s => s.CustomerId == customerId && s.Status == SessionStatuses.Open).Select(s => s.Id).ToListAsync(cancellationToken);
        foreach (var id in open)
        {
            await stock.ReleaseAsync(id, cancellationToken);
        }

        if (open.Count > 0)
        {
            await db.Set<CheckoutSession>().Where(s => open.Contains(s.Id) && s.Status == SessionStatuses.Open)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SessionStatuses.Expired), cancellationToken);
        }
    }

    internal static CheckoutAnswer Invalid(string field, string message, string title = "Check your checkout details") =>
        new(400, new Dictionary<string, object?>
        {
            ["type"] = ApiProblems.TypeFor(ApiErrorCodes.ValidationFailed),
            ["title"] = title,
            ["status"] = 400,
            ["code"] = ApiErrorCodes.ValidationFailed,
            ["errors"] = new Dictionary<string, string[]> { [field] = [message] },
        }, IsProblem: true);

    internal static CheckoutAnswer Problem(int status, string code, string title, Dictionary<string, object?>? extensions = null, bool retryable = false)
    {
        var body = new Dictionary<string, object?> { ["type"] = ApiProblems.TypeFor(code), ["title"] = title, ["status"] = status, ["code"] = code };
        foreach (var (key, value) in extensions ?? [])
        {
            body[key] = value;
        }

        return new CheckoutAnswer(status, body, IsProblem: true, Retryable: retryable);
    }
}
