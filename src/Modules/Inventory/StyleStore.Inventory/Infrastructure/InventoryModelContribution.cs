using Microsoft.EntityFrameworkCore;
using StyleStore.Inventory.Domain;
using StyleStore.Persistence;

namespace StyleStore.Inventory.Infrastructure;

/// <summary>
/// EF Core mapping for the "inventory" schema (LLD section 8). Must be registered after the
/// Catalog contribution: the foreign key to catalog.variants is declared by entity-type name so
/// this module never references Catalog's code.
/// </summary>
public sealed class InventoryModelContribution : IModelContribution
{
    public const string Schema = "inventory";

    /// <summary>Full name of the Catalog entity that stock rows point at.</summary>
    public const string CatalogVariantEntity = "StyleStore.Catalog.Domain.Variant";

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StockItem>(e =>
        {
            e.ToTable("stock", Schema, t =>
            {
                t.HasCheckConstraint("ck_stock_on_hand", "on_hand >= 0");
                t.HasCheckConstraint("ck_stock_reserved", "reserved >= 0 AND reserved <= on_hand");
            });
            e.HasKey(x => x.VariantId);
            e.Property(x => x.VariantId).ValueGeneratedNever();
            e.Property(x => x.Reserved).HasDefaultValue(0);
            // Sentinel -1: an explicit 0 ("never warn") must not be replaced by the column default of 3.
            e.Property(x => x.LowStockThreshold).HasDefaultValue(3).HasSentinel(-1);
            e.Property(x => x.Version).HasDefaultValue(0);
            e.HasOne(CatalogVariantEntity, null)
                .WithOne()
                .HasForeignKey(typeof(StockItem), nameof(StockItem.VariantId))
                .OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<Reservation>(e =>
        {
            e.ToTable("reservations", Schema, t =>
            {
                t.HasCheckConstraint("ck_reservations_quantity", "quantity > 0");
                t.HasCheckConstraint("ck_reservations_status", "status IN ('active','committed','released')");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Status).HasConversion(new LowerCaseEnumConverter<ReservationStatus>());
            e.HasIndex(x => x.ExpiresAt).HasFilter("status = 'active'").HasDatabaseName("ix_reservations_expiry");
            // Lookup columns for reserve, commit and release; not declared foreign keys in the LLD.
            e.HasIndex(x => x.VariantId);
            e.HasIndex(x => x.CheckoutSessionId);
        });

        // Not in the LLD's schema block (which lists only POST /account/stock-alerts): agreed for M4. The customer lives in
        // the identity schema; like the reservations' references it is a lookup column, not a declared foreign key.
        modelBuilder.Entity<StockAlert>(e =>
        {
            e.ToTable("stock_alerts", Schema);
            e.HasKey(x => new { x.CustomerId, x.VariantId });
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.VariantId).HasFilter("notified_at IS NULL").HasDatabaseName("ix_stock_alerts_pending");
            e.HasOne(CatalogVariantEntity, null)
                .WithMany()
                .HasForeignKey(nameof(StockAlert.VariantId))
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StockMovement>(e =>
        {
            e.ToTable("movements", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseSerialColumn(); // bigserial, as in the LLD
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.VariantId);
        });
    }
}
