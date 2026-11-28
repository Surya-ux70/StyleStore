using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Inventory.Domain;
using StyleStore.Migrations;
using StyleStore.Persistence;

namespace StyleStore.IntegrationTests;

[Collection(PostgresCollection.Name)]
public class ModelContributionDriftTests(PostgresFixture db)
{
    [Fact]
    public async Task The_API_registers_the_same_contributions_in_the_same_order_as_migrations()
    {
        await using var factory = new ApiFactory(db.ConnectionString);

        // Order matters: Inventory points at a Catalog entity, so Catalog must be applied first.
        var registered = factory.Services.GetServices<IModelContribution>().Select(c => c.GetType().FullName).ToList();
        var migrated = CommerceDbContextFactory.Contributions().Select(c => c.GetType().FullName).ToList();

        Assert.Equal(migrated, registered);
    }

    [Fact]
    public async Task The_API_model_links_stock_to_the_catalog_variant_without_a_code_reference()
    {
        await using var factory = new ApiFactory(db.ConnectionString);
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CommerceDbContext>();

        var stock = context.Model.FindEntityType(typeof(StockItem));

        Assert.NotNull(stock);
        var foreignKey = Assert.Single(stock.GetForeignKeys());
        Assert.Equal("StyleStore.Catalog.Domain.Variant", foreignKey.PrincipalEntityType.ClrType.FullName);
        Assert.Equal("variants", foreignKey.PrincipalEntityType.GetTableName());
        Assert.Equal("catalog", foreignKey.PrincipalEntityType.GetSchema());
    }

    [Fact]
    public void Contexts_built_from_different_modules_never_share_a_compiled_model()
    {
        // EF caches one model per context type per process; the cache key must include the module list.
        // A context with only Catalog is built FIRST, so a shared cache would hand the full set the small model.
        CommerceDbContext Build(params IModelContribution[] contributions) => new(
            new DbContextOptionsBuilder<CommerceDbContext>()
                .UseNpgsql("Host=localhost;Database=model_only")
                .UseSnakeCaseNamingConvention()
                .UseModuleAwareModelCache()
                .Options,
            contributions);

        using var small = Build(new ExtensionsContribution(), new StyleStore.Catalog.Infrastructure.CatalogModelContribution());
        using var full = Build([.. CommerceDbContextFactory.Contributions()]);

        Assert.Null(small.Model.FindEntityType(typeof(StyleStore.Identity.Domain.Customer)));
        Assert.NotNull(full.Model.FindEntityType(typeof(StyleStore.Identity.Domain.Customer)));
        Assert.NotNull(small.Model.FindEntityType(typeof(StyleStore.Catalog.Domain.Product)));
    }
}
