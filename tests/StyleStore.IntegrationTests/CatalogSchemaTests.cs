using Microsoft.EntityFrameworkCore;
using StyleStore.Migrations;

namespace StyleStore.IntegrationTests;

[Collection(PostgresCollection.Name)]
public class CatalogSchemaTests(PostgresFixture db)
{
    private static readonly string[] ExpectedTables =
    [
        "brands", "categories", "collection_products", "collections", "colours", "media",
        "product_categories", "product_types", "products", "search_synonyms", "size_charts", "variant_facets", "variants",
    ];

    [Fact]
    public async Task All_catalog_tables_exist()
    {
        var tables = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'catalog' ORDER BY 1",
            r => r.GetString(0));

        Assert.Equal(ExpectedTables, tables);
    }

    [Fact]
    public async Task Extensions_are_enabled_by_the_migration()
    {
        var names = await TestDb.QueryAsync(db.ConnectionString,
            "SELECT extname FROM pg_extension WHERE extname IN ('pg_trgm','pgcrypto') ORDER BY 1",
            r => r.GetString(0));

        Assert.Equal(["pg_trgm", "pgcrypto"], names);
    }

    [Fact]
    public async Task The_model_has_no_pending_changes_after_migrating()
    {
        await using var context = CommerceDbContextFactory.Create(db.ConnectionString);

        Assert.False(context.Database.HasPendingModelChanges(),
            "The EF model differs from the latest migration; add a migration.");
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
    }

    [Theory]
    [InlineData("ix_products_search", "USING gin (search_vector)")]
    [InlineData("ix_products_title_trgm", "USING gin (title gin_trgm_ops)")]
    [InlineData("ix_facets_lookup", "(key, value) WHERE in_stock")]
    public async Task Named_indexes_from_the_LLD_exist_with_the_right_definition(string index, string expectedFragment)
    {
        var definition = await TestDb.ScalarAsync<string>(db.ConnectionString,
            "SELECT indexdef FROM pg_indexes WHERE schemaname = 'catalog' AND indexname = @name",
            ("name", index));

        Assert.Contains(expectedFragment, definition);
    }

    [Theory]
    [InlineData("products", "(slug)")]
    [InlineData("colours", "(product_id, name)")]
    [InlineData("variants", "(sku)")]
    [InlineData("variants", "(barcode)")]
    [InlineData("variants", "(product_id, colour_id, size)")]
    [InlineData("categories", "(slug)")]
    [InlineData("collections", "(slug)")]
    [InlineData("brands", "(slug)")]
    public async Task Unique_constraints_from_the_LLD_exist(string table, string columns)
    {
        var count = await TestDb.ScalarAsync<long>(db.ConnectionString,
            "SELECT count(*) FROM pg_indexes WHERE schemaname = 'catalog' AND tablename = @t " +
            "AND indexdef LIKE 'CREATE UNIQUE INDEX%' AND indexdef LIKE '%' || @cols",
            ("t", table), ("cols", columns));

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Search_vector_is_a_stored_generated_column()
    {
        var generated = await TestDb.ScalarAsync<string>(db.ConnectionString,
            "SELECT is_generated FROM information_schema.columns " +
            "WHERE table_schema = 'catalog' AND table_name = 'products' AND column_name = 'search_vector'");

        Assert.Equal("ALWAYS", generated);
    }

    [Theory]
    [InlineData("variants", "price_minor", "bigint")]
    [InlineData("variants", "compare_at_minor", "bigint")]
    [InlineData("colours", "swatch_hex", "character")]
    [InlineData("products", "attributes", "jsonb")]
    [InlineData("products", "published_at", "timestamp with time zone")]
    [InlineData("media", "variant_keys", "jsonb")]
    [InlineData("collections", "rules", "jsonb")]
    [InlineData("size_charts", "measurements", "jsonb")]
    public async Task Column_types_match_the_LLD(string table, string column, string expectedType)
    {
        var type = await TestDb.ScalarAsync<string>(db.ConnectionString,
            "SELECT data_type FROM information_schema.columns " +
            "WHERE table_schema = 'catalog' AND table_name = @t AND column_name = @c",
            ("t", table), ("c", column));

        Assert.Equal(expectedType, type);
    }

    [Fact]
    public async Task Every_foreign_key_column_has_a_leading_btree_index()
    {
        // LLD section 8: "Every foreign key column used in joins gets a B-tree index."
        var unindexed = await TestDb.QueryAsync(db.ConnectionString,
            """
            SELECT c.conrelid::regclass::text || '.' || a.attname
              FROM pg_constraint c
              JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = c.conkey[1]
             WHERE c.contype = 'f'
               AND c.connamespace IN ('catalog'::regnamespace, 'inventory'::regnamespace, 'platform'::regnamespace, 'identity'::regnamespace)
               AND NOT EXISTS (SELECT 1 FROM pg_index i WHERE i.indrelid = c.conrelid AND i.indkey[0] = c.conkey[1])
             ORDER BY 1
            """,
            r => r.GetString(0));

        Assert.Empty(unindexed);
    }
}
