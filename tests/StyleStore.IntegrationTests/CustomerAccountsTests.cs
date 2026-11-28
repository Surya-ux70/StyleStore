using Microsoft.EntityFrameworkCore;
using StyleStore.Identity.Customers;
using StyleStore.Identity.Domain;
using StyleStore.Migrations;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.IntegrationTests;

/// <summary>Customer creation and profile edits under contention (each service gets its own DbContext, as each web request would).</summary>
[Collection(PostgresCollection.Name)]
public class CustomerAccountsTests(PostgresFixture db)
{
    private static string NewPhone() => "+919" + Random.Shared.NextInt64(100_000_000, 999_999_999);

    private async Task<T> WithAccounts<T>(Func<CustomerAccounts, Task<T>> action)
    {
        await using var context = CommerceDbContextFactory.Create(db.ConnectionString);
        return await action(new CustomerAccounts(context, new SystemClock()));
    }

    [Fact]
    public async Task Many_sign_ins_racing_for_a_new_phone_create_exactly_one_customer()
    {
        var phone = NewPhone();

        var customers = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => WithAccounts(a => a.FindOrCreateAsync(phone)))));

        Assert.Single(customers.Select(c => c.Id).Distinct());
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM identity.customers WHERE phone = @p", ("p", phone)));
    }

    [Fact]
    public async Task Signing_in_again_updates_last_login_and_keeps_the_profile()
    {
        var phone = NewPhone();
        var first = await WithAccounts(a => a.FindOrCreateAsync(phone));
        await WithAccounts(a => a.UpdateProfileAsync(first.Id, new ProfileChanges(true, "Asha", false, null, false, new Dictionary<string, string>())));
        await Task.Delay(20);

        var second = await WithAccounts(a => a.FindOrCreateAsync(phone));

        Assert.Equal(first.Id, second.Id);
        Assert.Equal("Asha", second.Name);
        Assert.True(second.LastLoginAt > first.LastLoginAt);
    }

    [Fact]
    public async Task Two_customers_racing_for_the_same_email_one_wins_and_the_other_is_told()
    {
        var a = await WithAccounts(x => x.FindOrCreateAsync(NewPhone()));
        var b = await WithAccounts(x => x.FindOrCreateAsync(NewPhone()));
        var email = $"race{Guid.NewGuid():N}@example.com";
        var change = new ProfileChanges(false, null, true, email, false, new Dictionary<string, string>());

        var results = await Task.WhenAll(
            Task.Run(() => WithAccounts(x => x.UpdateProfileAsync(a.Id, change))),
            Task.Run(() => WithAccounts(x => x.UpdateProfileAsync(b.Id, change))));

        Assert.Equal(1, results.Count(r => r.Profile is not null));
        Assert.Equal(1, results.Count(r => r.EmailInUse));
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM identity.customers WHERE email = @e", ("e", email)));
    }

    [Fact]
    public async Task Updating_a_customer_that_does_not_exist_gives_nothing()
    {
        var result = await WithAccounts(x => x.UpdateProfileAsync(Guid.NewGuid(), new ProfileChanges(true, "x", false, null, false, new Dictionary<string, string>())));

        Assert.Null(result.Profile);
        Assert.False(result.EmailInUse);
        Assert.Null(await WithAccounts(x => x.GetProfileAsync(Guid.NewGuid())));
    }
}
