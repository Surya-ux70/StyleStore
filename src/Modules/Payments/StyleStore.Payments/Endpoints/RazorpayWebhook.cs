using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StyleStore.Payments.Domain;
using StyleStore.Persistence;
using StyleStore.Web;

namespace StyleStore.Payments.Endpoints;

/// <summary>
/// POST /api/v1/webhooks/razorpay (LLD sections 6 and 9). The signature is checked before anything else; each event is
/// stored once in platform.webhook_events and repeats are acknowledged without effect. payment.captured and order.paid
/// queue the same FinalizeCheckout job the confirm call uses, so whichever comes second does nothing.
/// </summary>
public sealed class RazorpayWebhook(
    IPaymentGateway gateway, IWebhookInbox inbox, IPaymentLedger ledger, IJobQueue jobs, CommerceDbContext db, ILogger<RazorpayWebhook> logger)
{
    public const string Provider = "razorpay";

    public async Task<IResult> HandleAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        string body;
        using (var reader = new StreamReader(request.Body, Encoding.UTF8))
        {
            body = await reader.ReadToEndAsync(cancellationToken);
        }

        if (!gateway.VerifyWebhookSignature(body, request.Headers["X-Razorpay-Signature"].ToString()))
        {
            logger.LogWarning("Razorpay webhook with a bad signature was refused");
            return ApiProblems.Create(StatusCodes.Status400BadRequest, ApiErrorCodes.PaymentVerificationFailed, "Signature does not match");
        }

        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(body);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return ApiProblems.Validation(new Dictionary<string, string[]> { ["body"] = ["Not JSON."] });
        }

        var eventId = request.Headers["X-Razorpay-Event-Id"].ToString();
        if (string.IsNullOrWhiteSpace(eventId))
        {
            eventId = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await inbox.TryRecordAsync(Provider, eventId, body, cancellationToken))
        {
            return Results.Ok(new { received = true, duplicate = true });
        }

        var type = root.TryGetProperty("event", out var e) ? e.GetString() : null;
        switch (type)
        {
            case "payment.captured" or "order.paid":
                await CapturedAsync(root, cancellationToken);
                break;
            case "payment.failed":
                await FailedAsync(root, cancellationToken);
                break;
            case "refund.processed" or "refund.failed":
                await RefundAsync(root, type == "refund.processed" ? "processed" : "failed", cancellationToken);
                break;
            default:
                logger.LogInformation("Razorpay webhook {Event} ignored", type);
                break;
        }

        await inbox.MarkProcessedAsync(Provider, eventId, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return Results.Ok(new { received = true });
    }

    private async Task CapturedAsync(JsonElement root, CancellationToken cancellationToken)
    {
        var payment = Entity(root, "payment");
        var orderId = Text(payment, "order_id") ?? Text(Entity(root, "order"), "id");
        var record = orderId is null ? null : await ledger.FindByProviderOrderAsync(orderId, cancellationToken);
        if (record is null)
        {
            logger.LogWarning("Razorpay payment for unknown order {OrderId}", orderId);
            return;
        }

        await jobs.EnqueueAsync(
            SharedJobs.FinalizeCheckout,
            new { sessionId = record.CheckoutSessionId, providerPaymentId = Text(payment, "id") },
            new JobOptions(SharedJobs.FinalizeDedupeKey(record.CheckoutSessionId), MaxAttempts: 10),
            cancellationToken);
    }

    private async Task FailedAsync(JsonElement root, CancellationToken cancellationToken)
    {
        var payment = Entity(root, "payment");
        if (Text(payment, "order_id") is { } orderId && await ledger.FindByProviderOrderAsync(orderId, cancellationToken) is { } record)
        {
            await ledger.MarkFailedAsync(record.Id, Text(payment, "id"), cancellationToken);
        }
    }

    private async Task RefundAsync(JsonElement root, string status, CancellationToken cancellationToken)
    {
        var refund = Entity(root, "refund");
        var paymentId = Text(refund, "payment_id");
        var payment = paymentId is null ? null : await db.Set<Payment>().AsNoTracking().FirstOrDefaultAsync(p => p.ProviderPaymentId == paymentId, cancellationToken);
        if (payment is not null && Text(refund, "id") is { } refundId && refund.TryGetProperty("amount", out var amount))
        {
            await ledger.RecordRefundAsync(payment.Id, amount.GetInt64(), refundId, status, cancellationToken);
        }
    }

    /// <summary>payload.{name}.entity, or an empty object.</summary>
    private static JsonElement Entity(JsonElement root, string name) =>
        root.TryGetProperty("payload", out var payload) && payload.TryGetProperty(name, out var wrapper) && wrapper.TryGetProperty("entity", out var entity)
            ? entity
            : default;

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
