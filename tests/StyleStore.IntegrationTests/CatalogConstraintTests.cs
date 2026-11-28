using Npgsql;

namespace StyleStore.IntegrationTests;

/// <summary>Proves the database itself rejects bad data, using raw SQL so EF cannot hide a missing constraint.</summary>
[Collection(PostgresCollection.Name)]
public class CatalogConstraintTests(PostgresFixture db)
{
    private const string UniqueViolation = "23505";
    private const string ForeignKeyViolation = "23503";
    private const string CheckViolation = "23514";

    [Fact]
    public async Task Product_slug_must_be_unique()
    {
        var slug = "slug-" + Guid.NewGuid().ToString("N");
        await InsertProductAsync(slug);

        await AssertSqlStateAsync(UniqueViolation, () => InsertProductAsync(slug));
    }

    [Fact]
    public async Task Product_status_must_be_draft_active_or_archived()
    {
        await AssertSqlStateAsync(CheckViolation, () => TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.products (id, slug, title, product_type, hsn_code, status) " +
            "VALUES (@id, @slug, 't', 'shirt', '6205', 'published')",
            ("id", Guid.NewGuid()), ("slug", "s-" + Guid.NewGuid().ToString("N"))));
    }

    [Fact]
    public async Task Colour_name_is_unique_per_product_but_reusable_across_products()
    {
        var p1 = await InsertProductAsync();
        var p2 = await InsertProductAsync();
        await InsertColourAsync(p1, "Black");

        await AssertSqlStateAsync(UniqueViolation, () => InsertColourAsync(p1, "Black"));
        await InsertColourAsync(p2, "Black"); // does not throw
    }

    [Theory]
    [InlineData(0L, null)]
    [InlineData(-100L, null)]
    [InlineData(99900L, 99899L)]
    public async Task Variant_prices_must_be_positive_and_compare_at_never_below_price(long price, long? compareAt)
    {
        var (product, colour) = await InsertProductWithColourAsync();

        await AssertSqlStateAsync(CheckViolation, () => InsertVariantAsync(product, colour, "M", price, compareAt));
    }

    [Fact]
    public async Task Variant_accepts_compare_at_equal_to_or_above_price()
    {
        var (product, colour) = await InsertProductWithColourAsync();

        await InsertVariantAsync(product, colour, "S", 99900, 99900);
        await InsertVariantAsync(product, colour, "M", 99900, 149900);
        await InsertVariantAsync(product, colour, "L", 99900, null);
    }

    [Fact]
    public async Task Variant_is_unique_per_product_colour_and_size_and_sku_is_globally_unique()
    {
        var (product, colour) = await InsertProductWithColourAsync();
        var sku = "SKU-" + Guid.NewGuid().ToString("N");
        await InsertVariantAsync(product, colour, "M", 50000, sku: sku);

        await AssertSqlStateAsync(UniqueViolation, () => InsertVariantAsync(product, colour, "M", 50000));
        await AssertSqlStateAsync(UniqueViolation, () => InsertVariantAsync(product, colour, "L", 50000, sku: sku));
    }

    [Fact]
    public async Task Barcode_is_unique_when_present_and_may_be_null_many_times()
    {
        var (product, colour) = await InsertProductWithColourAsync();
        var barcode = "890" + Random.Shared.NextInt64(1_000_000_000, 9_999_999_999);
        await InsertVariantAsync(product, colour, "S", 50000, barcode: barcode);

        await AssertSqlStateAsync(UniqueViolation, () => InsertVariantAsync(product, colour, "M", 50000, barcode: barcode));
        await InsertVariantAsync(product, colour, "L", 50000, barcode: null);
        await InsertVariantAsync(product, colour, "XL", 50000, barcode: null);
    }

    [Theory]
    [InlineData("poster", "uploading")]
    [InlineData("model", "done")]
    public async Task Media_kind_and_status_are_restricted(string kind, string status)
    {
        var product = await InsertProductAsync();

        await AssertSqlStateAsync(CheckViolation, () => TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.media (id, product_id, kind, original_key, status) VALUES (@id, @p, @k, 'k', @s)",
            ("id", Guid.NewGuid()), ("p", product), ("k", kind), ("s", status)));
    }

    [Fact]
    public async Task A_product_with_variants_cannot_be_deleted()
    {
        var (product, colour) = await InsertProductWithColourAsync();
        await InsertVariantAsync(product, colour, "M", 50000);

        await AssertSqlStateAsync(ForeignKeyViolation, () => TestDb.ExecAsync(db.ConnectionString,
            "DELETE FROM catalog.products WHERE id = @id", ("id", product)));
    }

    [Fact]
    public async Task Deleting_a_variant_cascades_to_its_facets_only()
    {
        var (product, colour) = await InsertProductWithColourAsync();
        var keep = await InsertVariantAsync(product, colour, "S", 50000);
        var drop = await InsertVariantAsync(product, colour, "M", 50000);
        foreach (var variant in new[] { keep, drop })
        {
            await TestDb.ExecAsync(db.ConnectionString,
                "INSERT INTO catalog.variant_facets (variant_id, product_id, key, value, in_stock) VALUES (@v, @p, 'size', 'x', true)",
                ("v", variant), ("p", product));
        }

        await TestDb.ExecAsync(db.ConnectionString, "DELETE FROM catalog.variants WHERE id = @id", ("id", drop));

        var remaining = await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM catalog.variant_facets WHERE product_id = @p", ("p", product));
        Assert.Equal(1, remaining);
    }

    [Fact]
    public async Task Column_defaults_apply_when_values_are_omitted()
    {
        var product = await InsertProductAsync();
        var colour = await InsertColourAsync(product, "Navy");
        var variant = await InsertVariantAsync(product, colour, "M", 50000);
        var media = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.media (id, product_id, kind, original_key) VALUES (@id, @p, 'packshot', 'k')",
            ("id", media), ("p", product));
        var collection = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.collections (id, slug, title) VALUES (@id, @s, 't')",
            ("id", collection), ("s", "c-" + Guid.NewGuid().ToString("N")));

        var p = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT status, description, attributes::text, created_at IS NOT NULL, updated_at IS NOT NULL FROM catalog.products WHERE id = @id",
            r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetBoolean(4)), ("id", product));
        Assert.Equal(("draft", "", "{}", true, true), p.Single());

        Assert.Equal(0, await TestDb.ScalarAsync<int>(db.ConnectionString, "SELECT sort_order FROM catalog.colours WHERE id = @id", ("id", colour)));
        Assert.True(await TestDb.ScalarAsync<bool>(db.ConnectionString, "SELECT is_active FROM catalog.variants WHERE id = @id", ("id", variant)));
        var m = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT status, alt, sort_order, variant_keys::text FROM catalog.media WHERE id = @id",
            r => (r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3)), ("id", media));
        Assert.Equal(("uploading", "", 0, "{}"), m.Single());
        Assert.True(await TestDb.ScalarAsync<bool>(db.ConnectionString, "SELECT is_manual FROM catalog.collections WHERE id = @id", ("id", collection)));
    }

    [Theory]
    [InlineData("Slim Fit Denim Jeans", "{}", "jeans", true)]
    [InlineData("Slim Fit Denim Jeans", "{}", "denim jeans", true)]
    [InlineData("Slim Fit Denim Jeans", "{}", "shoes", false)]
    [InlineData("Plain Shirt", "{\"material\":\"Organic Cotton\"}", "cotton", true)]
    [InlineData("Plain Shirt", "{\"fit\":\"slim\"}", "slim", false)]
    public async Task Search_vector_covers_title_and_material_only(string title, string attributes, string query, bool matches)
    {
        var id = await InsertProductAsync(title: title, attributes: attributes);

        var found = await TestDb.ScalarAsync<bool>(db.ConnectionString,
            "SELECT search_vector @@ websearch_to_tsquery('simple', @q) FROM catalog.products WHERE id = @id",
            ("q", query), ("id", id));

        Assert.Equal(matches, found);
    }

    [Fact]
    public async Task Search_vector_follows_updates_to_the_title()
    {
        var id = await InsertProductAsync(title: "Slim Fit Denim Jeans");

        await TestDb.ExecAsync(db.ConnectionString, "UPDATE catalog.products SET title = 'Linen Shirt' WHERE id = @id", ("id", id));

        const string sql = "SELECT search_vector @@ websearch_to_tsquery('simple', @q) FROM catalog.products WHERE id = @id";
        Assert.False(await TestDb.ScalarAsync<bool>(db.ConnectionString, sql, ("q", "jeans"), ("id", id)));
        Assert.True(await TestDb.ScalarAsync<bool>(db.ConnectionString, sql, ("q", "linen"), ("id", id)));
    }

    // ---- helpers -------------------------------------------------------------------------

    private async Task<Guid> InsertProductAsync(string? slug = null, string title = "Test product", string attributes = "{}")
    {
        var id = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.products (id, slug, title, product_type, hsn_code, attributes) " +
            "VALUES (@id, @slug, @title, 'shirt', '6205', @attrs::jsonb)",
            ("id", id), ("slug", slug ?? "p-" + id.ToString("N")), ("title", title), ("attrs", attributes));
        return id;
    }

    private async Task<Guid> InsertColourAsync(Guid product, string name)
    {
        var id = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.colours (id, product_id, name, swatch_hex) VALUES (@id, @p, @n, '#000000')",
            ("id", id), ("p", product), ("n", name));
        return id;
    }

    private async Task<(Guid Product, Guid Colour)> InsertProductWithColourAsync()
    {
        var product = await InsertProductAsync();
        return (product, await InsertColourAsync(product, "Black"));
    }

    private async Task<Guid> InsertVariantAsync(
        Guid product, Guid colour, string size, long priceMinor, long? compareAt = null, string? sku = null, string? barcode = null)
    {
        var id = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.variants (id, product_id, colour_id, size, size_sort, sku, barcode, price_minor, compare_at_minor, weight_grams) " +
            "VALUES (@id, @p, @c, @size, 1, @sku, @barcode, @price, @cmp, 300)",
            ("id", id), ("p", product), ("c", colour), ("size", size),
            ("sku", sku ?? "SKU-" + id.ToString("N")), ("barcode", barcode),
            ("price", priceMinor), ("cmp", compareAt));
        return id;
    }

    private static async Task AssertSqlStateAsync(string expected, Func<Task> action)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(action);
        Assert.Equal(expected, ex.SqlState);
    }
}
