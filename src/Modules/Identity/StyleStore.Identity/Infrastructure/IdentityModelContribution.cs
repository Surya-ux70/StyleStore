using Microsoft.EntityFrameworkCore;
using StyleStore.Identity.Domain;
using StyleStore.Persistence;

namespace StyleStore.Identity.Infrastructure;

/// <summary>
/// EF Core mapping for the "identity" schema. otp_requests follows the LLD; created_at and locked_until are
/// additions the rate limits and the 15-minute lock need. addresses (also in the LLD's identity block) arrive with checkout in M5.
/// </summary>
public sealed class IdentityModelContribution : IModelContribution
{
    public const string Schema = "identity";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(e =>
        {
            e.ToTable("customers", Schema, t =>
            {
                t.HasCheckConstraint("ck_customers_phone", "phone ~ '^[+]91[6-9][0-9]{9}$'");
                t.HasCheckConstraint("ck_customers_email", "email = lower(email)");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Phone).HasMaxLength(13);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Email).HasMaxLength(254);
            e.Property(x => x.SavedSizesJson).HasColumnName("saved_sizes").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.Phone).IsUnique();
            e.HasIndex(x => x.Email).IsUnique().HasFilter("email IS NOT NULL");
        });

        modelBuilder.Entity<OtpRequest>(e =>
        {
            e.ToTable("otp_requests", Schema, t => t.HasCheckConstraint("ck_otp_requests_attempts", "attempts >= 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Phone).HasMaxLength(13);
            e.Property(x => x.Attempts).HasDefaultValue(0);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.Ip).HasColumnType("inet");
            e.HasIndex(x => new { x.Phone, x.ExpiresAt }).IsDescending(false, true).HasDatabaseName("ix_otp_phone");
            e.HasIndex(x => new { x.Ip, x.CreatedAt }).HasDatabaseName("ix_otp_ip");
        });

        modelBuilder.Entity<CustomerSession>(e =>
        {
            e.ToTable("sessions", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.LastSeenAt).HasDefaultValueSql("now()");
            e.Property(x => x.Ip).HasColumnType("inet");
            e.Property(x => x.UserAgent).HasMaxLength(300);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.CustomerId);
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
