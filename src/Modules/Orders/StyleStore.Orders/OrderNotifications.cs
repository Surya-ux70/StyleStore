using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using StyleStore.Orders.Checkout;
using StyleStore.Orders.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;
using StyleStore.SharedKernel.Email;
using StyleStore.SharedKernel.Sms;

namespace StyleStore.Orders;

/// <summary>
/// Order messages (Build Plan M5: "order placed" email and SMS; LLD section 9 apology on refunds). Emails go through the
/// outbox (SendEmail) and SMS through the SendSms job, deduplicated as "{event}:{id}:sms". Customers without an email get SMS only.
/// </summary>
public abstract class OrderMessageHandler(CommerceDbContext db, ICustomerDirectory customers, IOutbox outbox, IJobQueue jobs, IConfiguration configuration) : IOutboxHandler
{
    protected static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public abstract string EventType { get; }

    protected string BaseUrl => (configuration["App:StoreBaseUrl"] ?? "http://localhost:3000").TrimEnd('/');

    protected CommerceDbContext Db => db;

    public abstract Task HandleAsync(Guid messageId, string payloadJson, CancellationToken cancellationToken);

    protected async Task SendAsync(Guid customerId, string dedupeId, SmsTemplate template, Dictionary<string, string> smsVariables, string subject, string text, CancellationToken cancellationToken)
    {
        var contact = await customers.GetContactAsync(customerId, cancellationToken);
        if (contact is null)
        {
            return;
        }

        await jobs.EnqueueAsync(SharedJobs.SendSms, new { to = contact.Phone, template = template.ToString(), variables = smsVariables },
            new JobOptions($"{EventType}:{dedupeId}:sms", MaxAttempts: 5), cancellationToken);
        if (!string.IsNullOrWhiteSpace(contact.Email))
        {
            var greeting = string.IsNullOrWhiteSpace(contact.Name) ? "Hello" : $"Hello {contact.Name}";
            outbox.Enqueue(EmailOutbox.EventType, new EmailMessage(contact.Email, subject, $"{greeting},\n\n{text}\n\nStyleStore"));
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    protected Task<Order?> OrderAsync(Guid orderId, CancellationToken cancellationToken) =>
        db.Set<Order>().AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
}

/// <summary>OrderPlaced: the confirmation (or, for a COD order held for confirmation, the request to confirm).</summary>
public sealed class OrderPlacedHandler(CommerceDbContext db, ICustomerDirectory customers, IOutbox outbox, IJobQueue jobs, IConfiguration configuration)
    : OrderMessageHandler(db, customers, outbox, jobs, configuration)
{
    public override string EventType => FinalizeCheckout.OrderPlacedEvent;

    public override async Task HandleAsync(Guid messageId, string payloadJson, CancellationToken cancellationToken)
    {
        var orderId = JsonDocument.Parse(payloadJson).RootElement.GetProperty("orderId").GetGuid();
        var order = await OrderAsync(orderId, cancellationToken);
        if (order is null)
        {
            return;
        }

        var items = await Db.Set<OrderItem>().AsNoTracking().Where(i => i.OrderId == orderId).OrderBy(i => i.Title).ToListAsync(cancellationToken);
        var address = JsonSerializer.Deserialize<DeliveryAddress>(order.ShippingAddressJson, Json)!;
        var link = $"{BaseUrl}/account/orders/{order.Number}";
        var total = RupeeText.Format(order.TotalMinor);
        var held = order.Status == OrderStatuses.AwaitingConfirmation;

        var text = new StringBuilder();
        text.AppendLine(held
            ? $"Thanks for your order {order.Number}. Please confirm it so we can pack it: {link}\nUnconfirmed cash on delivery orders are cancelled after 24 hours."
            : $"Thanks for your order {order.Number}. We'll let you know when it ships.");
        text.AppendLine();
        foreach (var item in items)
        {
            text.AppendLine($"- {item.Title} ({item.Colour}, {item.Size}) x {item.Quantity}: {RupeeText.Format(item.UnitPriceMinor * item.Quantity - item.DiscountMinor)}");
        }

        text.AppendLine();
        if (order.DiscountMinor > 0)
        {
            text.AppendLine($"Discount{(order.CouponCode is null ? "" : $" ({order.CouponCode})")}: -{RupeeText.Format(order.DiscountMinor)}");
        }

        text.AppendLine($"Delivery: {(order.ShippingMinor == 0 ? "Free" : RupeeText.Format(order.ShippingMinor))}");
        if (order.CodFeeMinor > 0)
        {
            text.AppendLine($"Cash on delivery fee: {RupeeText.Format(order.CodFeeMinor)}");
        }

        text.AppendLine($"Total: {total} (includes GST of {RupeeText.Format(order.TaxMinor)})");
        text.AppendLine(order.PaymentMethod == PaymentMethods.Cod ? $"Please keep {total} ready to pay on delivery." : "Paid online.");
        text.AppendLine();
        text.AppendLine($"Delivering to: {address.Name}, {address.Line1}{(address.Line2 is null ? "" : ", " + address.Line2)}, {address.City}, {address.State} {address.Pincode}");
        text.AppendLine();
        text.Append($"Your order: {link}");

        await SendAsync(order.CustomerId, order.Id.ToString(), held ? SmsTemplate.OrderNeedsConfirmation : SmsTemplate.OrderPlaced,
            held ? new() { ["NUMBER"] = order.Number, ["LINK"] = link } : new() { ["NUMBER"] = order.Number, ["AMOUNT"] = total, ["LINK"] = link },
            held ? $"Please confirm your order {order.Number}" : $"Order {order.Number} confirmed", text.ToString(), cancellationToken);
    }
}

/// <summary>OrderCancelled: tells the customer (M5: unconfirmed COD orders cancelled after 24 hours).</summary>
public sealed class OrderCancelledHandler(CommerceDbContext db, ICustomerDirectory customers, IOutbox outbox, IJobQueue jobs, IConfiguration configuration)
    : OrderMessageHandler(db, customers, outbox, jobs, configuration)
{
    public override string EventType => "OrderCancelled";

    public override async Task HandleAsync(Guid messageId, string payloadJson, CancellationToken cancellationToken)
    {
        var orderId = JsonDocument.Parse(payloadJson).RootElement.GetProperty("orderId").GetGuid();
        if (await OrderAsync(orderId, cancellationToken) is not { } order)
        {
            return;
        }

        await SendAsync(order.CustomerId, order.Id.ToString(), SmsTemplate.OrderCancelled, new() { ["NUMBER"] = order.Number }, $"Order {order.Number} cancelled",
            $"Your cash on delivery order {order.Number} was cancelled because it wasn't confirmed within 24 hours. You haven't been charged. You're welcome to order again any time: {BaseUrl}",
            cancellationToken);
    }
}

/// <summary>CheckoutRefunded: the apology when a payment arrived after the stock was gone (LLD section 9).</summary>
public sealed class CheckoutRefundedHandler(CommerceDbContext db, ICustomerDirectory customers, IOutbox outbox, IJobQueue jobs, IConfiguration configuration)
    : OrderMessageHandler(db, customers, outbox, jobs, configuration)
{
    public override string EventType => FinalizeCheckout.CheckoutRefundedEvent;

    public override async Task HandleAsync(Guid messageId, string payloadJson, CancellationToken cancellationToken)
    {
        var root = JsonDocument.Parse(payloadJson).RootElement;
        var amount = RupeeText.Format(root.GetProperty("amountMinor").GetInt64());
        await SendAsync(root.GetProperty("customerId").GetGuid(), root.GetProperty("sessionId").GetGuid().ToString(), SmsTemplate.PaymentRefunded,
            new() { ["AMOUNT"] = amount }, "Sorry, we couldn't place your order",
            $"We're sorry: an item sold out while you were paying, so we couldn't place your order. We've refunded {amount} in full. Banks usually show it within 5 to 7 working days.",
            cancellationToken);
    }
}
