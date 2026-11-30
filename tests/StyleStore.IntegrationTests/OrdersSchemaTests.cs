using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using StyleStore.Orders;

namespace StyleStore.IntegrationTests;

/// <summary>The orders schema (LLD section 8): tables, constraints and the SS- order number sequence.</summary>
[Collection(PostgresCollection.Name)]
public class OrdersSchemaTests(PostgresFixture db)
{
    private async Task<Guid> NewCustomer()
    {
        var id = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString, "INSERT INTO identity.customers (id, phone) VALUES (@id, @phone)",
            ("id", id), ("phone", "+919" + Random.Shared.NextInt64(100_000_000, 999_999_999)));
        return id;
    }

    private Task InsertOrder(Guid id, Guid customer, string number, string status = "confirmed", Guid? session = null, long total = 100) =>
        TestDb.ExecAsync(db.ConnectionString,
            """
            INSERT INTO orders.orders (id, number, customer_id, status, payment_method, subtotal_minor, tax_minor, total_minor, shipping_address, checkout_session_id)
            VALUES (@id, @number, @customer, @status, 'prepaid', 100, 5, @total, '{}', @session)
            """, ("id", id), ("number", number), ("customer", customer), ("status", status), ("session", session), ("total", total));

    [Fact]
    public async Task The_orders_schema_has_its_tables()
    {
        var tables = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'orders' ORDER BY table_name", r => r.GetString(0));

        Assert.Equal(new[] { "checkout_sessions", "order_events", "order_items", "orders" }, tables);
    }

    [Fact]
    public async Task Order_numbers_come_from_the_sequence_as_SS_and_six_digits_and_never_repeat()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var numbers = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            using var scope = api.Services.CreateScope();
            numbers.Add(await scope.ServiceProvider.GetRequiredService<OrderNumbers>().NextAsync());
        }

        Assert.All(numbers, n => Assert.Matches("^SS-[0-9]{6,}$", n));
        Assert.Equal(3, numbers.Distinct().Count());
        Assert.Equal("SS-000042", OrderNumbers.Format(42));
        Assert.Equal("SS-1234567", OrderNumbers.Format(1_234_567));
    }

    [Fact]
    public async Task One_checkout_session_can_make_only_one_order()
    {
        var customer = await NewCustomer();
        var session = Guid.NewGuid();
        await InsertOrder(Guid.NewGuid(), customer, "T-" + Guid.NewGuid().ToString("N")[..10], session: session);

        var second = await Assert.ThrowsAsync<PostgresException>(() => InsertOrder(Guid.NewGuid(), customer, "T-" + Guid.NewGuid().ToString("N")[..10], session: session));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, second.SqlState);
    }

    [Theory]
    [InlineData("shipped-ish", 100)]
    [InlineData("confirmed", -1)]
    public async Task Unknown_statuses_and_negative_money_are_refused(string status, long total)
    {
        var customer = await NewCustomer();

        var error = await Assert.ThrowsAsync<PostgresException>(() => InsertOrder(Guid.NewGuid(), customer, "T-" + Guid.NewGuid().ToString("N")[..10], status, total: total));

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
    }
}
