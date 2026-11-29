using Microsoft.EntityFrameworkCore;
using StyleStore.Persistence;
using StyleStore.Shipping.Domain;

namespace StyleStore.Shipping.Infrastructure;

/// <summary>EF Core mapping for the "shipping" schema. M4 adds shipping.pincodes as written in the LLD; shipments arrive in M6.</summary>
public sealed class ShippingModelContribution : IModelContribution
{
    public const string Schema = "shipping";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Pincode>(e =>
        {
            e.ToTable("pincodes", Schema, t =>
            {
                t.HasCheckConstraint("ck_pincodes_pincode", "pincode ~ '^[1-9][0-9]{5}$'");
                t.HasCheckConstraint("ck_pincodes_eta", "eta_days_min IS NULL OR eta_days_max IS NULL OR eta_days_min <= eta_days_max");
            });
            e.HasKey(x => x.Code);
            e.Property(x => x.Code).HasColumnName("pincode").HasColumnType("char(6)");
            e.Property(x => x.StateCode).HasColumnType("char(2)");
            e.Property(x => x.RtoRate).HasColumnType("numeric(5,2)");
        });
    }
}
