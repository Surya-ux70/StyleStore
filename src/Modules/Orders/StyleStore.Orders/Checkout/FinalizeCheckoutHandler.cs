using System.Text.Json;
using Microsoft.Extensions.Logging;
using StyleStore.Persistence;

namespace StyleStore.Orders.Checkout;

/// <summary>
/// The FinalizeCheckout job (LLD section 15: queued by the Razorpay webhook, the confirm call when the payment is not in yet,
/// and reconciliation; dedupe checkout:{sessionId}, up to 10 attempts). A payment Razorpay does not report as captured yet
/// throws, so the job is retried with backoff.
/// </summary>
public sealed class FinalizeCheckoutHandler(FinalizeCheckout finalize, ILogger<FinalizeCheckoutHandler> logger) : IJobHandler
{
    public async Task HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        using var doc = JsonDocument.Parse(job.PayloadJson);
        var sessionId = doc.RootElement.GetProperty("sessionId").GetGuid();
        var paymentId = doc.RootElement.TryGetProperty("providerPaymentId", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

        var result = await finalize.RunAsync(sessionId, paymentId, paymentId is null ? "system" : "razorpay", cancellationToken);
        switch (result.Outcome)
        {
            case FinalizeOutcome.NotPaid:
                throw new InvalidOperationException($"Checkout session {sessionId}: Razorpay does not report a captured payment yet.");
            case FinalizeOutcome.NotFound:
                logger.LogWarning("FinalizeCheckout for unknown session {SessionId}", sessionId);
                break;
        }
    }
}
