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

        // Not in the LLD's schema block (which lists only the API): agreed for M4.
        modelBuilder.Entity<WishlistItem>(e =>
        {
            e.ToTable("wishlist_items", Schema);
            e.HasKey(x => new { x.CustomerId, x.ProductId });
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Address>(e =>
        {
            e.ToTable("addresses", Schema, t =>
            {
                t.HasCheckConstraint("ck_addresses_pincode", "pincode ~ '^[1-9][0-9]{5}$'");
                t.HasCheckConstraint("ck_addresses_phone", "phone ~ '^\\+91[6-9][0-9]{9}$'");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.StateCode).HasColumnType("char(2)");
            e.Property(x => x.Pincode).HasColumnType("char(6)");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.CustomerId);
            // At most one default per customer.
            e.HasIndex(x => x.CustomerId).IsUnique().HasFilter("is_default").HasDatabaseName("ux_addresses_default");
            e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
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

        ConfigureAdmins(modelBuilder);
    }

    /// <summary>Admin accounts live apart from customers: their own users, sessions, cookie and rules (M2 plan).</summary>
    private static void ConfigureAdmins(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AdminUser>(e =>
        {
            e.ToTable("admin_users", Schema, t =>
            {
                t.HasCheckConstraint("ck_admin_users_email", "email = lower(email)");
                t.HasCheckConstraint("ck_admin_users_role", "role IN ('owner','merchandiser','fulfilment','support')");
                t.HasCheckConstraint("ck_admin_users_failed_attempts", "failed_attempts >= 0");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Email).HasMaxLength(254);
            e.Property(x => x.Role).HasConversion(new LowerCaseEnumConverter<AdminRole>());
            e.Property(x => x.IsActive).HasDefaultValue(true); // EF infers "not set" = true from the initializer, so false is sent
            e.Property(x => x.FailedAttempts).HasDefaultValue(0);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.Email).IsUnique();
        });

        modelBuilder.Entity<AdminRecoveryCode>(e =>
        {
            e.ToTable("admin_recovery_codes", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasIndex(x => x.AdminUserId);
            e.HasIndex(x => x.CodeHash).IsUnique();
            e.HasOne<AdminUser>().WithMany().HasForeignKey(x => x.AdminUserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AdminSession>(e =>
        {
            e.ToTable("admin_sessions", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.LastSeenAt).HasDefaultValueSql("now()");
            e.Property(x => x.Ip).HasColumnType("inet");
            e.Property(x => x.UserAgent).HasMaxLength(300);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.AdminUserId);
            e.HasOne<AdminUser>().WithMany().HasForeignKey(x => x.AdminUserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AdminLoginChallenge>(e =>
        {
            e.ToTable("admin_login_challenges", Schema, t => t.HasCheckConstraint("ck_admin_login_challenges_attempts", "attempts >= 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.Attempts).HasDefaultValue(0);
            e.Property(x => x.Ip).HasColumnType("inet");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.AdminUserId);
            e.HasOne<AdminUser>().WithMany().HasForeignKey(x => x.AdminUserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AdminPasswordToken>(e =>
        {
            e.ToTable("admin_password_tokens", Schema, t => t.HasCheckConstraint("ck_admin_password_tokens_purpose", "purpose IN ('reset','invite')"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Purpose).HasConversion(new LowerCaseEnumConverter<AdminPasswordTokenPurpose>());
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.AdminUserId);
            e.HasOne<AdminUser>().WithMany().HasForeignKey(x => x.AdminUserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AdminDevice>(e =>
        {
            e.ToTable("admin_devices", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.UserAgent).HasMaxLength(300);
            e.HasIndex(x => new { x.AdminUserId, x.DeviceHash }).IsUnique();
            e.HasOne<AdminUser>().WithMany().HasForeignKey(x => x.AdminUserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
