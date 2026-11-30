using Microsoft.EntityFrameworkCore;
using StyleStore.Payments.Domain;
using StyleStore.Persistence;

namespace StyleStore.Payments.Infrastructure;

/// <summary>EF Core mapping for the "payments" schema: payments and refunds as in the LLD (plus timestamps).</summary>
public sealed class PaymentsModelContribution : IModelContribution
{
    public const string Schema = "payments";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Payment>(e =>
        {
            e.ToTable("payments", Schema, t =>
            {
                t.HasCheckConstraint("ck_payments_status", "status IN ('created','authorized','captured','failed','refunded','partially_refunded')");
                t.HasCheckConstraint("ck_payments_amount", "amount_minor > 0");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Provider).HasDefaultValue("razorpay");
            e.HasIndex(x => x.ProviderOrderId).IsUnique();
            e.HasIndex(x => x.ProviderPaymentId).IsUnique();
            e.HasIndex(x => x.CheckoutSessionId);
            e.HasIndex(x => x.OrderId);
            e.HasIndex(x => x.CreatedAt).HasFilter("status = 'created'").HasDatabaseName("ix_payments_pending");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<Refund>(e =>
        {
            e.ToTable("refunds", Schema, t =>
            {
                t.HasCheckConstraint("ck_refunds_status", "status IN ('pending','processed','failed')");
                t.HasCheckConstraint("ck_refunds_amount", "amount_minor > 0");
            });
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ProviderRefundId).IsUnique();
            e.HasIndex(x => x.PaymentId);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
