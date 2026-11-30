using Microsoft.EntityFrameworkCore;
using Npgsql;
using StyleStore.Inventory.Domain;
using StyleStore.Migrations;
using StyleStore.Platform.Domain;

namespace StyleStore.IntegrationTests;

[Collection(PostgresCollection.Name)]
public class InventoryPlatformTests(PostgresFixture db)
{
    private const string UniqueViolation = "23505";
    private const string ForeignKeyViolation = "23503";
    private const string CheckViolation = "23514";

    // ---- schema shape ---------------------------------------------------------------------

    [Theory]
    [InlineData("inventory", "movements,reservations,stock,stock_alerts")]
    [InlineData("platform", "audit_log,idempotency_keys,jobs,outbox_messages,settings,webhook_events")]
    public async Task Tables_exist_in_each_schema(string schema, string expected)
    {
        var tables = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = @s ORDER BY 1",
            r => r.GetString(0), ("s", schema));

        Assert.Equal(expected.Split(','), tables);
    }

    [Theory]
    [InlineData("ix_reservations_expiry", "(expires_at) WHERE (status = 'active'::text)")]
    [InlineData("ix_jobs_ready", "(run_after) WHERE (status = 'queued'::text)")]
    [InlineData("ix_outbox_pending", "(occurred_at) WHERE (processed_at IS NULL)")]
    public async Task Partial_indexes_from_the_LLD_exist(string index, string expectedFragment)
    {
        var definition = await TestDb.ScalarAsync<string>(db.ConnectionString,
            "SELECT indexdef FROM pg_indexes WHERE indexname = @name", ("name", index));

        Assert.Contains(expectedFragment, definition);
    }

    [Fact]
    public async Task Ids_of_movements_and_audit_log_are_bigserial_style_sequences()
    {
        var defaults = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT table_name, column_default FROM information_schema.columns " +
            "WHERE column_name = 'id' AND ((table_schema = 'inventory' AND table_name = 'movements') " +
            "OR (table_schema = 'platform' AND table_name = 'audit_log')) ORDER BY 1",
            r => (r.GetString(0), r.GetString(1)));

        Assert.Equal(2, defaults.Count);
        Assert.All(defaults, d => Assert.StartsWith("nextval(", d.Item2));
    }

    // ---- inventory.stock ------------------------------------------------------------------

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(5, -1)]
    [InlineData(5, 6)]
    public async Task Stock_rejects_negative_on_hand_negative_reserved_and_reserved_above_on_hand(int onHand, int reserved)
    {
        var variant = await InsertVariantAsync();

        await AssertSqlStateAsync(CheckViolation, () => TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO inventory.stock (variant_id, on_hand, reserved) VALUES (@v, @o, @r)",
            ("v", variant), ("o", onHand), ("r", reserved)));
    }

    [Fact]
    public async Task Stock_accepts_reserved_equal_to_on_hand_and_applies_defaults()
    {
        var variant = await InsertVariantAsync();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO inventory.stock (variant_id, on_hand, reserved) VALUES (@v, 4, 4)", ("v", variant));
        var other = await InsertVariantAsync();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO inventory.stock (variant_id, on_hand) VALUES (@v, 10)", ("v", other));

        var row = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT reserved, low_stock_threshold, version FROM inventory.stock WHERE variant_id = @v",
            r => (r.GetInt32(0), r.GetInt32(1), r.GetInt32(2)), ("v", other));

        Assert.Equal((0, 3, 0), row.Single());
    }

    [Fact]
    public async Task Stock_must_point_at_a_real_variant_and_a_stocked_variant_cannot_be_deleted()
    {
        await AssertSqlStateAsync(ForeignKeyViolation, () => TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO inventory.stock (variant_id, on_hand) VALUES (@v, 1)", ("v", Guid.NewGuid())));

        var variant = await InsertVariantAsync();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO inventory.stock (variant_id, on_hand) VALUES (@v, 1)", ("v", variant));

        await AssertSqlStateAsync(ForeignKeyViolation, () => TestDb.ExecAsync(db.ConnectionString,
            "DELETE FROM catalog.variants WHERE id = @v", ("v", variant)));
    }

    // ---- inventory.reservations / movements ------------------------------------------------

    [Fact]
    public async Task Reservations_need_a_positive_quantity_and_a_known_status()
    {
        const string sql = "INSERT INTO inventory.reservations (id, variant_id, quantity, checkout_session_id, expires_at, status) " +
                           "VALUES (@id, @v, @q, @s, now() + interval '15 minutes', @st)";
        var variant = Guid.NewGuid();

        await AssertSqlStateAsync(CheckViolation, () => TestDb.ExecAsync(db.ConnectionString, sql,
            ("id", Guid.NewGuid()), ("v", variant), ("q", 0), ("s", Guid.NewGuid()), ("st", "active")));
        await AssertSqlStateAsync(CheckViolation, () => TestDb.ExecAsync(db.ConnectionString, sql,
            ("id", Guid.NewGuid()), ("v", variant), ("q", 1), ("s", Guid.NewGuid()), ("st", "expired")));
        await TestDb.ExecAsync(db.ConnectionString, sql,
            ("id", Guid.NewGuid()), ("v", variant), ("q", 1), ("s", Guid.NewGuid()), ("st", "active"));
    }

    [Fact]
    public async Task Movement_ids_increase_and_created_at_defaults()
    {
        var variant = Guid.NewGuid();
        for (var i = 0; i < 2; i++)
        {
            await TestDb.ExecAsync(db.ConnectionString,
                "INSERT INTO inventory.movements (variant_id, delta, reason) VALUES (@v, @d, 'adjustment')",
                ("v", variant), ("d", i + 1));
        }

        var rows = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT id, created_at IS NOT NULL FROM inventory.movements WHERE variant_id = @v ORDER BY id",
            r => (r.GetInt64(0), r.GetBoolean(1)), ("v", variant));

        Assert.Equal(2, rows.Count);
        Assert.True(rows[1].Item1 > rows[0].Item1);
        Assert.All(rows, r => Assert.True(r.Item2));
    }

    // ---- platform -------------------------------------------------------------------------

    [Fact]
    public async Task Jobs_default_to_queued_and_dedupe_keys_are_unique_but_optional()
    {
        var key = "dedupe-" + Guid.NewGuid().ToString("N");
        var first = await InsertJobAsync(key);

        await AssertSqlStateAsync(UniqueViolation, () => InsertJobAsync(key));
        await InsertJobAsync(null);
        await InsertJobAsync(null); // many NULL dedupe keys are fine

        var row = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT status, attempts, max_attempts, run_after IS NOT NULL FROM platform.jobs WHERE id = @id",
            r => (r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.GetBoolean(3)), ("id", first));
        Assert.Equal(("queued", 0, 3, true), row.Single());
    }

    [Fact]
    public async Task Idempotency_keys_are_unique_per_scope()
    {
        var key = Guid.NewGuid();
        const string sql = "INSERT INTO platform.idempotency_keys (key, scope, request_hash) VALUES (@k, @s, '\\x01')";
        await TestDb.ExecAsync(db.ConnectionString, sql, ("k", key), ("s", "checkout"));

        await TestDb.ExecAsync(db.ConnectionString, sql, ("k", key), ("s", "returns")); // same key, other scope
        await AssertSqlStateAsync(UniqueViolation, () => TestDb.ExecAsync(db.ConnectionString, sql, ("k", key), ("s", "checkout")));
    }

    [Fact]
    public async Task Outbox_messages_start_unprocessed_with_zero_attempts()
    {
        var id = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO platform.outbox_messages (id, type, payload, occurred_at) VALUES (@id, 'ProductChanged', '{}'::jsonb, now())",
            ("id", id));

        var row = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT attempts, processed_at IS NULL FROM platform.outbox_messages WHERE id = @id",
            r => (r.GetInt32(0), r.GetBoolean(1)), ("id", id));

        Assert.Equal((0, true), row.Single());
    }

    // ---- EF round trips -------------------------------------------------------------------

    [Fact]
    public async Task StockItem_keeps_an_explicit_zero_threshold_and_defaults_to_three()
    {
        var zero = await InsertVariantAsync();
        var unset = await InsertVariantAsync();
        await using (var write = CommerceDbContextFactory.Create(db.ConnectionString))
        {
            write.Add(new StockItem { VariantId = zero, OnHand = 8, Reserved = 2, LowStockThreshold = 0, Version = 5 });
            write.Add(new StockItem { VariantId = unset, OnHand = 8 });
            await write.SaveChangesAsync();
        }

        await using var read = CommerceDbContextFactory.Create(db.ConnectionString);
        var zeroRow = await read.Set<StockItem>().AsNoTracking().SingleAsync(s => s.VariantId == zero);
        var unsetRow = await read.Set<StockItem>().AsNoTracking().SingleAsync(s => s.VariantId == unset);

        Assert.Equal((8, 2, 0, 5), (zeroRow.OnHand, zeroRow.Reserved, zeroRow.LowStockThreshold, zeroRow.Version));
        Assert.Equal((8, 0, 3, 0), (unsetRow.OnHand, unsetRow.Reserved, unsetRow.LowStockThreshold, unsetRow.Version));
    }

    [Fact]
    public async Task Inventory_rows_round_trip_and_enums_are_lower_case()
    {
        var variant = Guid.NewGuid();
        var session = Guid.NewGuid();
        var expires = new DateTimeOffset(2026, 11, 28, 10, 15, 0, TimeSpan.Zero);
        var reservation = new Reservation { Id = Guid.NewGuid(), VariantId = variant, Quantity = 2, CheckoutSessionId = session, ExpiresAt = expires, Status = ReservationStatus.Committed };
        var movement = new StockMovement { VariantId = variant, Delta = -2, Reason = "sale", RefId = session };
        await using (var write = CommerceDbContextFactory.Create(db.ConnectionString))
        {
            write.AddRange(reservation, movement);
            await write.SaveChangesAsync();
        }

        Assert.Equal("committed", await TestDb.ScalarAsync<string>(db.ConnectionString,
            "SELECT status FROM inventory.reservations WHERE id = @id", ("id", reservation.Id)));
        await using var read = CommerceDbContextFactory.Create(db.ConnectionString);
        var loaded = await read.Set<Reservation>().AsNoTracking().SingleAsync(r => r.Id == reservation.Id);
        Assert.Equal((2, session, expires, ReservationStatus.Committed), (loaded.Quantity, loaded.CheckoutSessionId, loaded.ExpiresAt, loaded.Status));
        Assert.True(movement.Id > 0); // generated by the database and read back
        var loadedMovement = await read.Set<StockMovement>().AsNoTracking().SingleAsync(m => m.Id == movement.Id);
        Assert.Equal((-2, "sale", (Guid?)session), (loadedMovement.Delta, loadedMovement.Reason, loadedMovement.RefId));
        Assert.NotEqual(default, loadedMovement.CreatedAt);
    }

    [Fact]
    public async Task Platform_rows_round_trip()
    {
        var job = new Job { Id = Guid.NewGuid(), Type = "RebuildFacets", PayloadJson = """{"productId":"x"}""", Status = JobStatus.Running, MaxAttempts = 5, DedupeKey = "rf-" + Guid.NewGuid().ToString("N") };
        var plainJob = new Job { Id = Guid.NewGuid(), Type = "Ping" };
        var outbox = new OutboxMessage { Id = Guid.NewGuid(), Type = "ProductChanged", PayloadJson = """{"id":1}""", OccurredAt = new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero) };
        var hash = new byte[] { 1, 2, 3, 250 };
        var idem = new IdempotencyKey { Key = Guid.NewGuid(), Scope = "checkout", RequestHash = hash, ResponseJson = """{"ok":true}""", StatusCode = 201 };
        var audit = new AuditLogEntry { Actor = "admin@example.com", Action = "product.update", Entity = "product", EntityId = "abc", BeforeJson = """{"price":1}""", AfterJson = """{"price":2}""" };
        await using (var write = CommerceDbContextFactory.Create(db.ConnectionString))
        {
            write.AddRange(job, plainJob, outbox, idem, audit);
            await write.SaveChangesAsync();
        }

        await using var read = CommerceDbContextFactory.Create(db.ConnectionString);
        var j = await read.Set<Job>().AsNoTracking().SingleAsync(x => x.Id == job.Id);
        Assert.Equal((JobStatus.Running, 5, 0), (j.Status, j.MaxAttempts, j.Attempts));
        var p = await read.Set<Job>().AsNoTracking().SingleAsync(x => x.Id == plainJob.Id);
        Assert.Equal((JobStatus.Queued, 3), (p.Status, p.MaxAttempts));
        Assert.NotEqual(default, p.RunAfter);

        var o = await read.Set<OutboxMessage>().AsNoTracking().SingleAsync(x => x.Id == outbox.Id);
        Assert.Null(o.ProcessedAt);
        Assert.Equal(0, o.Attempts);

        var i = await read.Set<IdempotencyKey>().AsNoTracking().SingleAsync(x => x.Key == idem.Key && x.Scope == "checkout");
        Assert.Equal(hash, i.RequestHash);
        Assert.Equal(201, i.StatusCode);
        Assert.NotEqual(default, i.CreatedAt);

        Assert.True(audit.Id > 0);
        var a = await read.Set<AuditLogEntry>().AsNoTracking().SingleAsync(x => x.Id == audit.Id);
        Assert.Equal(("admin@example.com", "product.update", "product", "abc"), (a.Actor, a.Action, a.Entity, a.EntityId));
        Assert.Contains("\"price\"", a.BeforeJson);
        Assert.NotEqual(default, a.CreatedAt);
    }

    // ---- helpers --------------------------------------------------------------------------

    private async Task<Guid> InsertVariantAsync()
    {
        var product = Guid.NewGuid();
        var colour = Guid.NewGuid();
        var variant = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.products (id, slug, title, product_type, hsn_code) VALUES (@p, @s, 'T', 'shirt', '6205')",
            ("p", product), ("s", "inv-" + product.ToString("N")));
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.colours (id, product_id, name, swatch_hex) VALUES (@c, @p, 'Black', '#000000')",
            ("c", colour), ("p", product));
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.variants (id, product_id, colour_id, size, size_sort, sku, price_minor, weight_grams) " +
            "VALUES (@v, @p, @c, 'M', 1, @sku, 50000, 300)",
            ("v", variant), ("p", product), ("c", colour), ("sku", "SKU-" + variant.ToString("N")));
        return variant;
    }

    private async Task<Guid> InsertJobAsync(string? dedupeKey)
    {
        var id = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO platform.jobs (id, type, payload, dedupe_key) VALUES (@id, 'Ping', '{}'::jsonb, @k)",
            ("id", id), ("k", dedupeKey));
        return id;
    }

    private static async Task AssertSqlStateAsync(string expected, Func<Task> action)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(action);
        Assert.Equal(expected, ex.SqlState);
    }
}
