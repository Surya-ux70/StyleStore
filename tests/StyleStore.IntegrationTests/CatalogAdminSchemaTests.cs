using System.Text.Json;
using Npgsql;

namespace StyleStore.IntegrationTests;

/// <summary>M3 catalog additions: product types, product tags and the wider media table.</summary>
[Collection(PostgresCollection.Name)]
public class CatalogAdminSchemaTests(PostgresFixture db)
{
    private async Task<Guid> InsertProduct(string type = "shirt")
    {
        var id = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.products (id, slug, title, product_type, hsn_code) VALUES (@id, @slug, 'T', @type, '6205')",
            ("id", id), ("slug", $"p-{id:N}"), ("type", type));
        return id;
    }

    [Fact]
    public async Task The_six_starting_product_types_exist_with_sizes_and_an_attribute_form()
    {
        var types = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT slug, sizes, requires_size_chart, attribute_schema::text FROM catalog.product_types WHERE id::text LIKE '00000000-0000-0000-0000-00000000a%' ORDER BY sort_order",
            r => (Slug: r.GetString(0), Sizes: r.GetFieldValue<string[]>(1), SizeChart: r.GetBoolean(2), Schema: r.GetString(3)));

        Assert.Equal(new[] { "shirt", "t-shirt", "jeans", "trousers", "jacket", "shoes" }, types.Select(t => t.Slug));
        Assert.Contains("M", types[0].Sizes);
        Assert.Contains("32", types[2].Sizes);
        Assert.False(types[5].SizeChart);
        using var schema = JsonDocument.Parse(types[0].Schema);
        var fit = schema.RootElement.GetProperty("fields").EnumerateArray().First();
        Assert.Equal("fit", fit.GetProperty("key").GetString());
        Assert.True(fit.GetProperty("required").GetBoolean());
        Assert.Contains("Slim", fit.GetProperty("options").EnumerateArray().Select(o => o.GetString()));
    }

    [Fact]
    public async Task A_product_must_use_a_known_product_type()
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => InsertProduct("spaceship"));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
    }

    [Fact]
    public async Task Product_types_have_plain_slugs()
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.product_types (id, slug, name, requires_size_chart) VALUES (gen_random_uuid(), 'Bad Slug', 'x', false)"));

        Assert.Equal("ck_product_types_slug", error.ConstraintName);
    }

    [Fact]
    public async Task Tags_default_to_none_and_hold_a_list()
    {
        var id = await InsertProduct();
        Assert.Empty(await TestDb.ScalarAsync<string[]>(db.ConnectionString, "SELECT tags FROM catalog.products WHERE id = @id", ("id", id)));

        await TestDb.ExecAsync(db.ConnectionString, "UPDATE catalog.products SET tags = ARRAY['linen','summer'] WHERE id = @id", ("id", id));

        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM catalog.products WHERE id = @id AND tags @> ARRAY['linen']", ("id", id)));
    }

    [Fact]
    public async Task Library_images_need_no_product_but_product_photos_do()
    {
        const string insert = "INSERT INTO catalog.media (id, purpose, product_id, kind, original_key, crop) VALUES (gen_random_uuid(), @purpose, @product, 'packshot', 'k', @crop)";
        var product = await InsertProduct();

        await TestDb.ExecAsync(db.ConnectionString, insert, ("purpose", "banner"), ("product", null), ("crop", "mobile"));
        await TestDb.ExecAsync(db.ConnectionString, insert, ("purpose", "product"), ("product", product), ("crop", null));

        Assert.Equal("ck_media_product", (await Assert.ThrowsAsync<PostgresException>(() =>
            TestDb.ExecAsync(db.ConnectionString, insert, ("purpose", "product"), ("product", null), ("crop", null)))).ConstraintName);
        Assert.Equal("ck_media_purpose", (await Assert.ThrowsAsync<PostgresException>(() =>
            TestDb.ExecAsync(db.ConnectionString, insert, ("purpose", "poster"), ("product", null), ("crop", null)))).ConstraintName);
        Assert.Equal("ck_media_crop", (await Assert.ThrowsAsync<PostgresException>(() =>
            TestDb.ExecAsync(db.ConnectionString, insert, ("purpose", "banner"), ("product", null), ("crop", "tablet")))).ConstraintName);
    }

    [Fact]
    public async Task A_photo_can_be_marked_deleted_and_starts_out_uploading()
    {
        var id = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO catalog.media (id, product_id, kind, original_key) VALUES (@id, @p, 'model', 'k')", ("id", id), ("p", await InsertProduct()));
        Assert.Equal("uploading", await TestDb.ScalarAsync<string>(db.ConnectionString, "SELECT status FROM catalog.media WHERE id = @id", ("id", id)));

        await TestDb.ExecAsync(db.ConnectionString, "UPDATE catalog.media SET status = 'deleted' WHERE id = @id", ("id", id));
    }
}
