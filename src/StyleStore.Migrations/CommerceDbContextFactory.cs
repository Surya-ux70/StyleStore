using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using StyleStore.Cart.Infrastructure;
using StyleStore.Catalog.Infrastructure;
using StyleStore.Content.Infrastructure;
using StyleStore.Identity.Infrastructure;
using StyleStore.Inventory.Infrastructure;
using StyleStore.Orders.Infrastructure;
using StyleStore.Payments.Infrastructure;
using StyleStore.Persistence;
using StyleStore.Platform.Infrastructure;
using StyleStore.Pricing.Infrastructure;
using StyleStore.SharedKernel;
using StyleStore.Shipping.Infrastructure;

namespace StyleStore.Migrations;

/// <summary>
/// Builds <see cref="CommerceDbContext"/> outside the web host: for `dotnet ef`, and for tests
/// that need a migrated database. <see cref="Contributions"/> must list every module that owns
/// tables; a test checks it against what the API registers in DI, so the two cannot drift.
/// </summary>
public sealed class CommerceDbContextFactory : IDesignTimeDbContextFactory<CommerceDbContext>
{
    /// <summary>Order matters: Inventory points at a Catalog entity, so Catalog comes first. Keep Program.cs in the same order.</summary>
    public static IReadOnlyList<IModelContribution> Contributions() =>
    [
        new ExtensionsContribution(),
        new CatalogModelContribution(),
        new InventoryModelContribution(),
        new PlatformModelContribution(),
        new IdentityModelContribution(),
        new ContentModelContribution(),
        new ShippingModelContribution(),
        new PricingModelContribution(),
        new CartModelContribution(),
        new OrdersModelContribution(),
        new PaymentsModelContribution(),
    ];

    public static CommerceDbContext Create(string connectionString)
    {
        var options = new DbContextOptionsBuilder<CommerceDbContext>()
            .UseNpgsql(connectionString, o => o.MigrationsAssembly(PersistenceModule.MigrationsAssemblyName))
            .UseSnakeCaseNamingConvention()
            .UseModuleAwareModelCache()
            .Options;
        return new CommerceDbContext(options, Contributions());
    }

    /// <summary>Used by `dotnet ef`. Reads the repo .env; `migrations add` never connects, `database update` does.</summary>
    public CommerceDbContext CreateDbContext(string[] args)
    {
        DotEnv.LoadNearest(Directory.GetCurrentDirectory());
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Default")
            ?? "Host=localhost;Port=5432;Database=stylestore;Username=postgres";
        return Create(connectionString);
    }
}
