using System.Net;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Identity;
using StyleStore.Identity.Domain;
using StyleStore.Migrations;

namespace StyleStore.IntegrationTests;

/// <summary>The identity schema as migrated: tables, constraints, indexes and the EF round trip.</summary>
[Collection(PostgresCollection.Name)]
public class IdentitySchemaTests(PostgresFixture db)
{
    private const string GoodPhone = "+919876543210";

    private static string UniquePhone() => "+9198" + Random.Shared.NextInt64(10_000_000, 99_999_999);

    private async Task<Guid> InsertCustomer(string? phone = null, string? email = null)
    {
        var id = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO identity.customers (id, phone, email) VALUES (@id, @phone, @email)",
            ("id", id), ("phone", phone ?? UniquePhone()), ("email", email));
        return id;
    }

    private static async Task<PostgresException> Violation(Task task) => await Assert.ThrowsAsync<PostgresException>(() => task);

    // ---------- shape ----------

    [Fact]
    public async Task All_identity_tables_exist()
    {
        var tables = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'identity' ORDER BY 1", r => r.GetString(0));

        Assert.Equal(
            new[] { "addresses", "admin_devices", "admin_login_challenges", "admin_password_tokens", "admin_recovery_codes", "admin_sessions", "admin_users", "customers", "otp_requests", "sessions", "wishlist_items" },
            tables);
    }

    [Theory]
    [InlineData("customers", "saved_sizes", "jsonb")]
    [InlineData("customers", "created_at", "timestamp with time zone")]
    [InlineData("otp_requests", "code_hash", "bytea")]
    [InlineData("otp_requests", "ip", "inet")]
    [InlineData("otp_requests", "locked_until", "timestamp with time zone")]
    [InlineData("sessions", "token_hash", "bytea")]
    [InlineData("sessions", "ip", "inet")]
    public async Task Columns_have_the_intended_types(string table, string column, string type)
    {
        var actual = await TestDb.ScalarAsync<string>(db.ConnectionString,
            "SELECT data_type FROM information_schema.columns WHERE table_schema = 'identity' AND table_name = @t AND column_name = @c",
            ("t", table), ("c", column));

        Assert.Equal(type, actual);
    }

    [Fact]
    public async Task The_phone_index_is_ordered_newest_expiry_first_as_in_the_LLD()
    {
        var definition = await TestDb.ScalarAsync<string>(db.ConnectionString,
            "SELECT indexdef FROM pg_indexes WHERE schemaname = 'identity' AND indexname = 'ix_otp_phone'");

        Assert.Contains("(phone, expires_at DESC)", definition);
    }

    // ---------- customers ----------

    [Theory]
    [InlineData("+919876543210")]
    [InlineData("+916000000000")]
    [InlineData("+919999999999")]
    public async Task Indian_mobile_numbers_in_E164_form_are_accepted(string phone)
    {
        await TestDb.ExecAsync(db.ConnectionString, "DELETE FROM identity.customers WHERE phone = @p", ("p", phone));

        await InsertCustomer(phone);
    }

    [Theory]
    [InlineData("9876543210")] // no country code
    [InlineData("+911234567890")] // Indian mobiles start with 6-9
    [InlineData("+9198765432101")] // too long
    [InlineData("+91987654321")] // too short
    [InlineData("+449876543210")] // not India
    [InlineData(" +919876543210")] // stray space
    [InlineData("+91 9876543210")]
    [InlineData("+91abcdefghij")]
    [InlineData("")]
    public async Task Anything_else_is_rejected_by_the_database(string phone)
    {
        var error = await Violation(InsertCustomer(phone));

        // Either the CHECK rejects the shape, or varchar(13) rejects the length first.
        Assert.Contains(error.SqlState, new[] { PostgresErrorCodes.CheckViolation, PostgresErrorCodes.StringDataRightTruncation });
    }

    [Fact]
    public async Task A_phone_number_belongs_to_one_customer()
    {
        var phone = UniquePhone();
        await InsertCustomer(phone);

        var error = await Violation(InsertCustomer(phone));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
    }

    [Fact]
    public async Task Emails_are_lower_case_and_unique_but_optional()
    {
        var email = $"shopper{Guid.NewGuid():N}@example.com";
        await InsertCustomer(email: email);

        Assert.Equal(PostgresErrorCodes.CheckViolation, (await Violation(InsertCustomer(email: "Shopper@Example.com"))).SqlState);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, (await Violation(InsertCustomer(email: email))).SqlState);

        // Many customers may have no email at all.
        await InsertCustomer();
        await InsertCustomer();
    }

    [Fact]
    public async Task Saved_sizes_default_to_an_empty_object()
    {
        var id = await InsertCustomer();

        var sizes = await TestDb.ScalarAsync<string>(db.ConnectionString, "SELECT saved_sizes::text FROM identity.customers WHERE id = @id", ("id", id));

        Assert.Equal("{}", sizes);
    }

    // ---------- OTP requests ----------

    [Fact]
    public async Task Otp_attempts_cannot_go_negative()
    {
        var error = await Violation(TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO identity.otp_requests (id, phone, code_hash, attempts, expires_at) VALUES (gen_random_uuid(), @p, '\\x00', -1, now())",
            ("p", GoodPhone)));

        Assert.Equal("ck_otp_requests_attempts", error.ConstraintName);
    }

    [Fact]
    public async Task A_new_otp_request_starts_with_no_attempts_and_a_creation_time()
    {
        var id = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO identity.otp_requests (id, phone, code_hash, expires_at) VALUES (@id, @p, '\\x01', now() + interval '5 minutes')",
            ("id", id), ("p", GoodPhone));

        var row = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT attempts, created_at <= now(), consumed_at IS NULL, locked_until IS NULL FROM identity.otp_requests WHERE id = @id",
            r => (Attempts: r.GetInt32(0), Created: r.GetBoolean(1), Open: r.GetBoolean(2), Unlocked: r.GetBoolean(3)), ("id", id));

        Assert.Equal((0, true, true, true), row.Single());
    }

    // ---------- sessions ----------

    [Fact]
    public async Task A_session_needs_a_real_customer_and_a_unique_token()
    {
        var customer = await InsertCustomer();
        const string insert =
            "INSERT INTO identity.sessions (id, customer_id, token_hash, expires_at) VALUES (gen_random_uuid(), @c, @t, now() + interval '30 days')";
        var token = new byte[] { 1, 2, 3, (byte)Random.Shared.Next(256), (byte)Random.Shared.Next(256) };
        await TestDb.ExecAsync(db.ConnectionString, insert, ("c", customer), ("t", token));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, (await Violation(TestDb.ExecAsync(db.ConnectionString, insert, ("c", customer), ("t", token)))).SqlState);
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, (await Violation(TestDb.ExecAsync(db.ConnectionString, insert, ("c", Guid.NewGuid()), ("t", new byte[] { 9, 9 })))).SqlState);
    }

    [Fact]
    public async Task Deleting_a_customer_deletes_their_sessions()
    {
        var customer = await InsertCustomer();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO identity.sessions (id, customer_id, token_hash, expires_at) VALUES (gen_random_uuid(), @c, @t, now() + interval '30 days')",
            ("c", customer), ("t", Guid.NewGuid().ToByteArray()));

        await TestDb.ExecAsync(db.ConnectionString, "DELETE FROM identity.customers WHERE id = @c", ("c", customer));

        Assert.Equal(0, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM identity.sessions WHERE customer_id = @c", ("c", customer)));
    }

    // ---------- EF mapping ----------

    [Fact]
    public async Task Entities_round_trip_through_EF_Core()
    {
        var customer = new Customer
        {
            Id = Guid.NewGuid(),
            Phone = UniquePhone(),
            Name = "Asha",
            Email = $"asha{Guid.NewGuid():N}@example.com",
            SavedSizesJson = """{"shirt":"M","jeans":"32"}""",
            CreatedAt = DateTimeOffset.UtcNow,
            LastLoginAt = DateTimeOffset.UtcNow,
        };
        var otp = new OtpRequest
        {
            Id = Guid.NewGuid(),
            Phone = customer.Phone,
            CodeHash = [1, 2, 3, 4],
            CreatedAt = DateTimeOffset.UtcNow,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
            Ip = IPAddress.Parse("203.0.113.7"),
        };
        var session = new CustomerSession
        {
            Id = Guid.NewGuid(),
            CustomerId = customer.Id,
            TokenHash = Guid.NewGuid().ToByteArray(),
            CreatedAt = DateTimeOffset.UtcNow,
            LastSeenAt = DateTimeOffset.UtcNow,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(30),
            Ip = IPAddress.Parse("2001:db8::1"),
            UserAgent = "Mozilla/5.0 test",
        };

        await using (var write = CommerceDbContextFactory.Create(db.ConnectionString))
        {
            write.AddRange(customer, otp, session);
            await write.SaveChangesAsync();
        }

        await using var read = CommerceDbContextFactory.Create(db.ConnectionString);
        var c = await read.Set<Customer>().SingleAsync(x => x.Id == customer.Id);
        var o = await read.Set<OtpRequest>().SingleAsync(x => x.Id == otp.Id);
        var s = await read.Set<CustomerSession>().SingleAsync(x => x.Id == session.Id);

        Assert.Equal("Asha", c.Name);
        Assert.Contains("\"shirt\"", c.SavedSizesJson);
        Assert.Equal(0, o.Attempts);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, o.CodeHash);
        Assert.Equal(IPAddress.Parse("203.0.113.7"), o.Ip);
        Assert.Null(o.ConsumedAt);
        Assert.Equal(IPAddress.Parse("2001:db8::1"), s.Ip);
        Assert.Equal(customer.Id, s.CustomerId);
        Assert.InRange((s.ExpiresAt - s.CreatedAt).TotalDays, 29.9, 30.1);
    }

    // ---------- module isolation ----------

    [Fact]
    public void The_identity_module_does_not_reference_other_modules()
    {
        var references = typeof(IdentityModule).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();

        Assert.DoesNotContain(references, name => name is "StyleStore.Catalog" or "StyleStore.Inventory" or "StyleStore.Platform");
    }
}
