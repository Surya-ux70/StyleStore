using Microsoft.EntityFrameworkCore;
using StyleStore.Persistence;
using StyleStore.Platform.Domain;

namespace StyleStore.Platform.Infrastructure;

/// <summary>EF Core mapping for the "platform" schema: outbox, job queue, idempotency keys, the admin audit log and store settings.</summary>
public sealed class PlatformModelContribution : IModelContribution
{
    public const string Schema = "platform";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OutboxMessage>(e =>
        {
            e.ToTable("outbox_messages", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.PayloadJson).HasColumnName("payload").HasColumnType("jsonb");
            e.Property(x => x.Attempts).HasDefaultValue(0);
            e.HasIndex(x => x.OccurredAt).HasFilter("processed_at IS NULL").HasDatabaseName("ix_outbox_pending");
        });

        modelBuilder.Entity<Job>(e =>
        {
            e.ToTable("jobs", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.PayloadJson).HasColumnName("payload").HasColumnType("jsonb");
            e.Property(x => x.Status)
                .HasConversion(new LowerCaseEnumConverter<JobStatus>())
                .HasDefaultValue(JobStatus.Queued);
            e.Property(x => x.Attempts).HasDefaultValue(0);
            e.Property(x => x.MaxAttempts).HasDefaultValue(3);
            e.Property(x => x.RunAfter).HasDefaultValueSql("now()");
            e.HasIndex(x => x.DedupeKey).IsUnique();
            e.HasIndex(x => x.RunAfter).HasFilter("status = 'queued'").HasDatabaseName("ix_jobs_ready");
        });

        modelBuilder.Entity<IdempotencyKey>(e =>
        {
            e.ToTable("idempotency_keys", Schema);
            e.HasKey(x => new { x.Key, x.Scope });
            e.Property(x => x.ResponseJson).HasColumnName("response").HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<StoreSetting>(e =>
        {
            e.ToTable("settings", Schema);
            e.HasKey(x => x.Key);
            e.Property(x => x.ValueJson).HasColumnName("value").HasColumnType("jsonb");
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<WebhookEvent>(e =>
        {
            e.ToTable("webhook_events", Schema);
            e.HasKey(x => new { x.Provider, x.EventId });
            e.Property(x => x.PayloadJson).HasColumnName("payload").HasColumnType("jsonb");
            e.Property(x => x.ReceivedAt).HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<AuditLogEntry>(e =>
        {
            e.ToTable("audit_log", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseSerialColumn();
            e.Property(x => x.BeforeJson).HasColumnName("before").HasColumnType("jsonb");
            e.Property(x => x.AfterJson).HasColumnName("after").HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => new { x.Entity, x.EntityId });
        });
    }
}
