using Microsoft.EntityFrameworkCore;
using StyleStore.Orders.Domain;
using StyleStore.Persistence;

namespace StyleStore.Orders.Infrastructure;

/// <summary>EF Core mapping for the "orders" schema: orders, order_items, order_events, checkout_sessions and the order number sequence.</summary>
public sealed class OrdersModelContribution : IModelContribution
{
    public const string Schema = "orders";

    public const string NumberSequence = "order_number_seq";

    public const string IdentityCustomerEntity = "StyleStore.Identity.Domain.Customer";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<long>(NumberSequence, Schema).StartsAt(1).IncrementsBy(1);

        modelBuilder.Entity<Order>(e =>
        {
            e.ToTable("orders", Schema, t =>
            {
                t.HasCheckConstraint("ck_orders_payment_method", "payment_method IN ('prepaid','cod')");
                t.HasCheckConstraint("ck_orders_status", $"status IN ({string.Join(",", OrderStatuses.All.Select(s => $"'{s}'"))})");
                t.HasCheckConstraint("ck_orders_money", "subtotal_minor >= 0 AND discount_minor >= 0 AND shipping_minor >= 0 AND cod_fee_minor >= 0 AND tax_minor >= 0 AND total_minor >= 0");
            });
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => x.CheckoutSessionId).IsUnique();
            e.HasIndex(x => new { x.CustomerId, x.PlacedAt }).IsDescending(false, true).HasDatabaseName("ix_orders_customer");
            e.Property(x => x.ShippingAddressJson).HasColumnName("shipping_address").HasColumnType("jsonb");
            e.Property(x => x.PlacedAt).HasDefaultValueSql("now()");
            e.Property(x => x.DiscountMinor).HasDefaultValue(0L);
            e.Property(x => x.ShippingMinor).HasDefaultValue(0L);
            e.Property(x => x.CodFeeMinor).HasDefaultValue(0L);
            e.Property(x => x.Version).HasDefaultValue(0).IsConcurrencyToken();
            e.HasOne(IdentityCustomerEntity, null).WithMany().HasForeignKey(nameof(Order.CustomerId)).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OrderItem>(e =>
        {
            e.ToTable("order_items", Schema, t => t.HasCheckConstraint("ck_order_items_quantity", "quantity > 0"));
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId);
            e.HasIndex(x => x.VariantId);
            e.Property(x => x.TaxRate).HasColumnType("numeric(5,2)");
            e.Property(x => x.DiscountMinor).HasDefaultValue(0L);
            e.HasOne<Order>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OrderEvent>(e =>
        {
            e.ToTable("order_events", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseSerialColumn();
            e.HasIndex(x => x.OrderId);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasOne<Order>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CheckoutSession>(e =>
        {
            e.ToTable("checkout_sessions", Schema, t =>
            {
                t.HasCheckConstraint("ck_checkout_sessions_status", "status IN ('open','completed','expired','failed')");
                t.HasCheckConstraint("ck_checkout_sessions_payment_method", "payment_method IN ('prepaid','cod')");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.LinesJson).HasColumnName("lines").HasColumnType("jsonb");
            e.Property(x => x.TotalsJson).HasColumnName("totals").HasColumnType("jsonb");
            e.Property(x => x.AddressJson).HasColumnName("address").HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.CustomerId);
            e.HasIndex(x => x.ExpiresAt).HasFilter("status = 'open'").HasDatabaseName("ix_checkout_sessions_open");
            e.HasOne(IdentityCustomerEntity, null).WithMany().HasForeignKey(nameof(CheckoutSession.CustomerId)).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
