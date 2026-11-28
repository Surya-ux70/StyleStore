using Microsoft.Extensions.DependencyInjection;
using StyleStore.Migrations;
using StyleStore.Persistence;

namespace StyleStore.IntegrationTests;

[Collection(PostgresCollection.Name)]
public class ModelContributionDriftTests(PostgresFixture db)
{
    [Fact]
    public async Task The_API_registers_exactly_the_contributions_that_migrations_are_built_from()
    {
        await using var factory = new ApiFactory(db.ConnectionString);

        var registered = factory.Services.GetServices<IModelContribution>().Select(c => c.GetType().FullName).Order().ToList();
        var migrated = CommerceDbContextFactory.Contributions().Select(c => c.GetType().FullName).Order().ToList();

        Assert.Equal(migrated, registered);
    }
}
