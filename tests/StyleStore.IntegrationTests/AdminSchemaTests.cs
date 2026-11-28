using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Catalog.Domain;
using StyleStore.Identity.Domain;
using StyleStore.Migrations;

namespace StyleStore.IntegrationTests;

/// <summary>The admin tables, and the "explicit false is saved" rule for boolean columns with a true default.</summary>
[Collection(PostgresCollection.Name)]
public class AdminSchemaTests(PostgresFixture db)
{
    private static string NewEmail() => $"admin{Guid.NewGuid():N}@example.com";

    private async Task<Guid> InsertAdmin(string? email = null, string role = "owner")
    {
        var id = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO identity.admin_users (id, email, role) VALUES (@id, @e, @r)", ("id", id), ("e", email ?? NewEmail()), ("r", role));
        return id;
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("merchandiser")]
    [InlineData("fulfilment")]
    [InlineData("support")]
    public async Task The_four_roles_are_accepted(string role)
    {
        await InsertAdmin(role: role);
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("boss")]
    [InlineData("")]
    public async Task Anything_else_is_not_a_role(string role)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => InsertAdmin(role: role));

        Assert.Equal("ck_admin_users_role", error.ConstraintName);
    }

    [Fact]
    public async Task Admin_emails_are_lower_case_and_unique()
    {
        var email = NewEmail();
        await InsertAdmin(email);

        Assert.Equal(PostgresErrorCodes.UniqueViolation, (await Assert.ThrowsAsync<PostgresException>(() => InsertAdmin(email))).SqlState);
        Assert.Equal("ck_admin_users_email", (await Assert.ThrowsAsync<PostgresException>(() => InsertAdmin("Admin@Example.com"))).ConstraintName);
    }

    [Fact]
    public async Task A_new_admin_is_active_with_no_failed_attempts_and_no_second_factor()
    {
        var id = await InsertAdmin();

        var row = (await TestDb.QueryAsync(db.ConnectionString,
            "SELECT is_active, failed_attempts, totp_secret IS NULL, password_hash IS NULL FROM identity.admin_users WHERE id = @id",
            r => (Active: r.GetBoolean(0), Failed: r.GetInt32(1), NoTotp: r.GetBoolean(2), NoPassword: r.GetBoolean(3)), ("id", id))).Single();

        Assert.Equal((true, 0, true, true), row);
    }

    [Fact]
    public async Task Deleting_an_admin_removes_their_sessions_codes_challenges_tokens_and_devices()
    {
        var id = await InsertAdmin();
        await TestDb.ExecAsync(db.ConnectionString,
            """
            INSERT INTO identity.admin_sessions (id, admin_user_id, token_hash, expires_at) VALUES (gen_random_uuid(), @id, gen_random_bytes(32), now());
            INSERT INTO identity.admin_recovery_codes (id, admin_user_id, code_hash) VALUES (gen_random_uuid(), @id, gen_random_bytes(32));
            INSERT INTO identity.admin_login_challenges (id, admin_user_id, token_hash, expires_at) VALUES (gen_random_uuid(), @id, gen_random_bytes(32), now());
            INSERT INTO identity.admin_password_tokens (id, admin_user_id, token_hash, purpose, expires_at) VALUES (gen_random_uuid(), @id, gen_random_bytes(32), 'invite', now());
            INSERT INTO identity.admin_devices (id, admin_user_id, device_hash, first_seen_at, last_seen_at) VALUES (gen_random_uuid(), @id, gen_random_bytes(32), now(), now());
            """, ("id", id));

        await TestDb.ExecAsync(db.ConnectionString, "DELETE FROM identity.admin_users WHERE id = @id", ("id", id));

        foreach (var table in new[] { "admin_sessions", "admin_recovery_codes", "admin_login_challenges", "admin_password_tokens", "admin_devices" })
        {
            Assert.Equal(0, await TestDb.ScalarAsync<long>(db.ConnectionString, $"SELECT count(*) FROM identity.{table} WHERE admin_user_id = @id", ("id", id)));
        }
    }

    [Fact]
    public async Task Password_token_purposes_are_checked()
    {
        var id = await InsertAdmin();

        var error = await Assert.ThrowsAsync<PostgresException>(() => TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO identity.admin_password_tokens (id, admin_user_id, token_hash, purpose, expires_at) VALUES (gen_random_uuid(), @id, gen_random_bytes(32), 'magic', now())",
            ("id", id)));

        Assert.Equal("ck_admin_password_tokens_purpose", error.ConstraintName);
    }

    [Fact]
    public async Task An_admin_round_trips_through_EF_with_the_role_stored_in_lower_case()
    {
        var admin = new AdminUser { Id = Guid.NewGuid(), Email = NewEmail(), Role = AdminRole.Fulfilment, CreatedAt = DateTimeOffset.UtcNow, TotpSecret = [1, 2, 3] };
        await using (var write = CommerceDbContextFactory.Create(db.ConnectionString))
        {
            write.Add(admin);
            await write.SaveChangesAsync();
        }

        await using var read = CommerceDbContextFactory.Create(db.ConnectionString);
        var loaded = await read.Set<AdminUser>().SingleAsync(a => a.Id == admin.Id);

        Assert.Equal(AdminRole.Fulfilment, loaded.Role);
        Assert.Equal(new byte[] { 1, 2, 3 }, loaded.TotpSecret);
        Assert.Equal("fulfilment", await TestDb.ScalarAsync<string>(db.ConnectionString, "SELECT role FROM identity.admin_users WHERE id = @id", ("id", admin.Id)));
    }

    // ---------- boolean columns whose database default is true ----------

    [Fact]
    public async Task An_inactive_admin_saved_through_EF_stays_inactive()
    {
        var admin = new AdminUser { Id = Guid.NewGuid(), Email = NewEmail(), Role = AdminRole.Support, IsActive = false, CreatedAt = DateTimeOffset.UtcNow };
        await using (var write = CommerceDbContextFactory.Create(db.ConnectionString))
        {
            write.Add(admin);
            await write.SaveChangesAsync();
        }

        Assert.False(await TestDb.ScalarAsync<bool>(db.ConnectionString, "SELECT is_active FROM identity.admin_users WHERE id = @id", ("id", admin.Id)));
    }

    [Fact]
    public async Task An_inactive_variant_and_a_rule_based_collection_saved_through_EF_keep_their_false()
    {
        // Guard: the database default is true, and EF must still send an explicit false. EF infers the "not set" value from the
        // property initializer (= true); if that initializer is ever removed, false would be left out and saved as true.
        await using var write = CommerceDbContextFactory.Create(db.ConnectionString);
        var product = new Product { Id = Guid.NewGuid(), Slug = $"p-{Guid.NewGuid():N}", Title = "Sentinel Shirt", ProductType = "shirt", HsnCode = "6205", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        var colour = new Colour { Id = Guid.NewGuid(), ProductId = product.Id, Name = "Black", SwatchHex = "#000000" };
        var variant = new Variant { Id = Guid.NewGuid(), ProductId = product.Id, ColourId = colour.Id, Size = "M", Sku = $"SKU-{Guid.NewGuid():N}", PriceMinor = 99900, WeightGrams = 300, IsActive = false };
        var collection = new Collection { Id = Guid.NewGuid(), Slug = $"c-{Guid.NewGuid():N}", Title = "Rule based", IsManual = false, RulesJson = "{}" };
        write.AddRange(product, colour, variant, collection);
        await write.SaveChangesAsync();

        Assert.False(await TestDb.ScalarAsync<bool>(db.ConnectionString, "SELECT is_active FROM catalog.variants WHERE id = @id", ("id", variant.Id)));
        Assert.False(await TestDb.ScalarAsync<bool>(db.ConnectionString, "SELECT is_manual FROM catalog.collections WHERE id = @id", ("id", collection.Id)));
    }
}
