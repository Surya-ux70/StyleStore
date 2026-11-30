using Microsoft.EntityFrameworkCore;
using StyleStore.Orders.Domain;
using StyleStore.Persistence;
using StyleStore.Web;

namespace StyleStore.Orders.Checkout;

/// <summary>POST /checkout/sessions/{id}/confirm. Prepaid sends what Razorpay's widget returned; COD sends nothing.</summary>
public sealed record ConfirmCheckoutRequest(string? RazorpayOrderId, string? RazorpayPaymentId, string? RazorpaySignature);

/// <summary>The order the confirm call made (or found). <see cref="Status"/> is "pending" while the payment is still being confirmed.</summary>
public sealed record ConfirmCheckoutResponse(string? OrderNumber, string Status);

/// <summary>
/// The confirm call (LLD section 9 step 5): for prepaid, checks the widget's signature with the key secret before anything
/// else, then runs <see cref="FinalizeCheckout"/>. When Razorpay has not reported the capture yet, the FinalizeCheckout job is
/// queued and the answer is 202 pending; the webhook or reconciliation completes the order.
/// </summary>
public sealed class ConfirmCheckout(CommerceDbContext db, FinalizeCheckout finalize, IPaymentGateway gateway, IPaymentLedger ledger, IJobQueue jobs)
{
    public async Task<CheckoutAnswer> ConfirmAsync(Guid customerId, Guid sessionId, ConfirmCheckoutRequest? request, CancellationToken cancellationToken = default)
    {
        var session = await db.Set<CheckoutSession>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId && s.CustomerId == customerId, cancellationToken);
        if (session is null)
        {
            return CheckoutService.Problem(404, ApiErrorCodes.NotFound, "Checkout not found");
        }

        string? paymentId = null;
        if (session.PaymentMethod == PaymentMethods.Prepaid)
        {
            var payment = await ledger.FindBySessionAsync(sessionId, cancellationToken);
            if (payment?.ProviderOrderId is not { } providerOrder
                || request?.RazorpayOrderId != providerOrder
                || string.IsNullOrWhiteSpace(request.RazorpayPaymentId)
                || string.IsNullOrWhiteSpace(request.RazorpaySignature)
                || !gateway.VerifyPaymentSignature(providerOrder, request.RazorpayPaymentId, request.RazorpaySignature))
            {
                return CheckoutService.Problem(400, ApiErrorCodes.PaymentVerificationFailed, "We couldn't verify this payment. If money was taken, it will be refunded or your order confirmed within 15 minutes.");
            }

            paymentId = request.RazorpayPaymentId;
        }

        var result = await finalize.RunAsync(sessionId, paymentId, "customer", cancellationToken);
        switch (result.Outcome)
        {
            case FinalizeOutcome.Created or FinalizeOutcome.AlreadyDone:
                return new CheckoutAnswer(200, new ConfirmCheckoutResponse(result.OrderNumber, result.Status!));
            case FinalizeOutcome.NotPaid:
                await jobs.EnqueueAsync(SharedJobs.FinalizeCheckout, new { sessionId, providerPaymentId = paymentId },
                    new JobOptions(SharedJobs.FinalizeDedupeKey(sessionId), MaxAttempts: 10), cancellationToken);
                return new CheckoutAnswer(202, new ConfirmCheckoutResponse(null, "pending"));
            case FinalizeOutcome.Expired:
                return CheckoutService.Problem(409, ApiErrorCodes.CheckoutExpired, result.Refunded
                    ? "Sorry, an item sold out while you were paying. Your payment is being refunded in full."
                    : "Your checkout timed out and an item has sold out. Please check your bag.");
            default:
                return CheckoutService.Problem(404, ApiErrorCodes.NotFound, "Checkout not found");
        }
    }
}
