using Microsoft.EntityFrameworkCore;
using StyleStore.Persistence;
using StyleStore.Pricing.Domain;

namespace StyleStore.Pricing.Infrastructure;

/// <summary>EF Core mapping for the "pricing" schema: pricing.coupons (LLD, plus is_active and created_at) and coupon_redemptions.</summary>
public sealed class PricingModelContribution : IModelContribution
{
    public const string Schema = "pricing";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Coupon>(e =>
        {
            e.ToTable("coupons", Schema, t =>
            {
                t.HasCheckConstraint("ck_coupons_kind", "kind IN ('percent','flat','free_shipping','bxgy')");
                t.HasCheckConstraint("ck_coupons_code", "code ~ '^[A-Z0-9][A-Z0-9-]{2,29}$'");
                t.HasCheckConstraint("ck_coupons_value", "value >= 0 AND (kind <> 'percent' OR value BETWEEN 1 AND 90) AND (kind <> 'bxgy' OR value BETWEEN 1 AND 100)");
                t.HasCheckConstraint("ck_coupons_dates", "starts_at IS NULL OR ends_at IS NULL OR starts_at < ends_at");
                t.HasCheckConstraint("ck_coupons_limits", "(usage_limit IS NULL OR usage_limit > 0) AND (per_customer_limit IS NULL OR per_customer_limit > 0) AND used_count >= 0");
            });
            e.HasKey(x => x.Code);
            e.Property(x => x.RulesJson).HasColumnName("rules").HasColumnType("jsonb");
            e.Property(x => x.UsedCount).HasDefaultValue(0);
            e.Property(x => x.IsActive).HasDefaultValue(true).HasSentinel(false);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<CouponRedemption>(e =>
        {
            e.ToTable("coupon_redemptions", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseSerialColumn();
            e.HasIndex(x => new { x.Code, x.OrderId }).IsUnique();
            e.HasIndex(x => new { x.Code, x.CustomerId });
            e.Property(x => x.RedeemedAt).HasDefaultValueSql("now()");
            e.HasOne<Coupon>().WithMany().HasForeignKey(x => x.Code).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
