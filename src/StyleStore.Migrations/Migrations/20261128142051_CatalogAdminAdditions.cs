using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace StyleStore.Migrations.Migrations
{
    /// <inheritdoc />
    public partial class CatalogAdminAdditions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_media_status",
                schema: "catalog",
                table: "media");

            migrationBuilder.AlterColumn<string>(
                name: "product_type",
                schema: "catalog",
                table: "products",
                type: "character varying(50)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<string[]>(
                name: "tags",
                schema: "catalog",
                table: "products",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            migrationBuilder.AlterColumn<Guid>(
                name: "product_id",
                schema: "catalog",
                table: "media",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "content_type",
                schema: "catalog",
                table: "media",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "created_at",
                schema: "catalog",
                table: "media",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.AddColumn<string>(
                name: "crop",
                schema: "catalog",
                table: "media",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "failure_reason",
                schema: "catalog",
                table: "media",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "file_name",
                schema: "catalog",
                table: "media",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "purpose",
                schema: "catalog",
                table: "media",
                type: "text",
                nullable: false,
                defaultValue: "product");

            migrationBuilder.AddColumn<long>(
                name: "size_bytes",
                schema: "catalog",
                table: "media",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "product_types",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    slug = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    attribute_schema = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{\"fields\":[]}'::jsonb"),
                    sizes = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    requires_size_chart = table.Column<bool>(type: "boolean", nullable: false),
                    hsn_code = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false, defaultValue: ""),
                    sort_order = table.Column<int>(type: "integer", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_product_types", x => x.id);
                    table.UniqueConstraint("ak_product_type_slug", x => x.slug);
                    table.CheckConstraint("ck_product_types_slug", "slug ~ '^[a-z0-9]+(-[a-z0-9]+)*$'");
                });

            migrationBuilder.InsertData(
                schema: "catalog",
                table: "product_types",
                columns: new[] { "id", "attribute_schema", "hsn_code", "name", "requires_size_chart", "sizes", "slug" },
                values: new object[] { new Guid("00000000-0000-0000-0000-00000000a001"), "{\"fields\":[{\"key\":\"fit\",\"label\":\"Fit\",\"type\":\"select\",\"options\":[\"Slim\",\"Regular\",\"Relaxed\",\"Oversized\"],\"required\":true},{\"key\":\"material\",\"label\":\"Material\",\"type\":\"text\",\"required\":true},{\"key\":\"care\",\"label\":\"Care\",\"type\":\"text\",\"required\":false},{\"key\":\"occasion\",\"label\":\"Occasion\",\"type\":\"select\",\"options\":[\"Casual\",\"Work\",\"Formal\",\"Party\",\"Sport\"],\"required\":false},{\"key\":\"season\",\"label\":\"Season\",\"type\":\"select\",\"options\":[\"All season\",\"Summer\",\"Winter\",\"Monsoon\"],\"required\":false}]}", "6205", "Shirt", true, new[] { "XS", "S", "M", "L", "XL", "XXL", "3XL" }, "shirt" });

            migrationBuilder.InsertData(
                schema: "catalog",
                table: "product_types",
                columns: new[] { "id", "attribute_schema", "hsn_code", "name", "requires_size_chart", "sizes", "slug", "sort_order" },
                values: new object[,]
                {
                    { new Guid("00000000-0000-0000-0000-00000000a002"), "{\"fields\":[{\"key\":\"fit\",\"label\":\"Fit\",\"type\":\"select\",\"options\":[\"Slim\",\"Regular\",\"Oversized\"],\"required\":true},{\"key\":\"material\",\"label\":\"Material\",\"type\":\"text\",\"required\":true},{\"key\":\"care\",\"label\":\"Care\",\"type\":\"text\",\"required\":false},{\"key\":\"occasion\",\"label\":\"Occasion\",\"type\":\"select\",\"options\":[\"Casual\",\"Work\",\"Formal\",\"Party\",\"Sport\"],\"required\":false},{\"key\":\"season\",\"label\":\"Season\",\"type\":\"select\",\"options\":[\"All season\",\"Summer\",\"Winter\",\"Monsoon\"],\"required\":false}]}", "6109", "T-shirt", true, new[] { "XS", "S", "M", "L", "XL", "XXL", "3XL" }, "t-shirt", 1 },
                    { new Guid("00000000-0000-0000-0000-00000000a003"), "{\"fields\":[{\"key\":\"fit\",\"label\":\"Fit\",\"type\":\"select\",\"options\":[\"Skinny\",\"Slim\",\"Straight\",\"Tapered\",\"Relaxed\",\"Bootcut\"],\"required\":true},{\"key\":\"material\",\"label\":\"Material\",\"type\":\"text\",\"required\":true},{\"key\":\"care\",\"label\":\"Care\",\"type\":\"text\",\"required\":false},{\"key\":\"occasion\",\"label\":\"Occasion\",\"type\":\"select\",\"options\":[\"Casual\",\"Work\",\"Formal\",\"Party\",\"Sport\"],\"required\":false},{\"key\":\"season\",\"label\":\"Season\",\"type\":\"select\",\"options\":[\"All season\",\"Summer\",\"Winter\",\"Monsoon\"],\"required\":false}]}", "6203", "Jeans", true, new[] { "28", "30", "32", "34", "36", "38", "40" }, "jeans", 2 },
                    { new Guid("00000000-0000-0000-0000-00000000a004"), "{\"fields\":[{\"key\":\"fit\",\"label\":\"Fit\",\"type\":\"select\",\"options\":[\"Slim\",\"Regular\",\"Tapered\",\"Relaxed\"],\"required\":true},{\"key\":\"material\",\"label\":\"Material\",\"type\":\"text\",\"required\":true},{\"key\":\"care\",\"label\":\"Care\",\"type\":\"text\",\"required\":false},{\"key\":\"occasion\",\"label\":\"Occasion\",\"type\":\"select\",\"options\":[\"Casual\",\"Work\",\"Formal\",\"Party\",\"Sport\"],\"required\":false},{\"key\":\"season\",\"label\":\"Season\",\"type\":\"select\",\"options\":[\"All season\",\"Summer\",\"Winter\",\"Monsoon\"],\"required\":false}]}", "6203", "Trousers", true, new[] { "28", "30", "32", "34", "36", "38", "40" }, "trousers", 3 },
                    { new Guid("00000000-0000-0000-0000-00000000a005"), "{\"fields\":[{\"key\":\"fit\",\"label\":\"Fit\",\"type\":\"select\",\"options\":[\"Slim\",\"Regular\",\"Relaxed\"],\"required\":true},{\"key\":\"material\",\"label\":\"Material\",\"type\":\"text\",\"required\":true},{\"key\":\"care\",\"label\":\"Care\",\"type\":\"text\",\"required\":false},{\"key\":\"occasion\",\"label\":\"Occasion\",\"type\":\"select\",\"options\":[\"Casual\",\"Work\",\"Formal\",\"Party\",\"Sport\"],\"required\":false},{\"key\":\"season\",\"label\":\"Season\",\"type\":\"select\",\"options\":[\"All season\",\"Summer\",\"Winter\",\"Monsoon\"],\"required\":false}]}", "6201", "Jacket", true, new[] { "XS", "S", "M", "L", "XL", "XXL", "3XL" }, "jacket", 4 },
                    { new Guid("00000000-0000-0000-0000-00000000a006"), "{\"fields\":[{\"key\":\"fit\",\"label\":\"Fit\",\"type\":\"select\",\"options\":[\"Regular\",\"Wide\"],\"required\":true},{\"key\":\"material\",\"label\":\"Material\",\"type\":\"text\",\"required\":true},{\"key\":\"care\",\"label\":\"Care\",\"type\":\"text\",\"required\":false},{\"key\":\"occasion\",\"label\":\"Occasion\",\"type\":\"select\",\"options\":[\"Casual\",\"Work\",\"Formal\",\"Party\",\"Sport\"],\"required\":false},{\"key\":\"season\",\"label\":\"Season\",\"type\":\"select\",\"options\":[\"All season\",\"Summer\",\"Winter\",\"Monsoon\"],\"required\":false}]}", "6403", "Shoes", false, new[] { "UK6", "UK7", "UK8", "UK9", "UK10", "UK11", "UK12" }, "shoes", 5 }
                });

            migrationBuilder.CreateIndex(
                name: "ix_products_product_type",
                schema: "catalog",
                table: "products",
                column: "product_type");

            migrationBuilder.CreateIndex(
                name: "ix_products_tags",
                schema: "catalog",
                table: "products",
                column: "tags")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "ix_media_purpose_status",
                schema: "catalog",
                table: "media",
                columns: new[] { "purpose", "status" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_media_crop",
                schema: "catalog",
                table: "media",
                sql: "crop IS NULL OR crop IN ('desktop','mobile')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_media_product",
                schema: "catalog",
                table: "media",
                sql: "purpose <> 'product' OR product_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_media_purpose",
                schema: "catalog",
                table: "media",
                sql: "purpose IN ('product','banner','look','article')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_media_status",
                schema: "catalog",
                table: "media",
                sql: "status IN ('uploading','processing','ready','failed','deleted')");

            migrationBuilder.CreateIndex(
                name: "ix_product_types_slug",
                schema: "catalog",
                table: "product_types",
                column: "slug",
                unique: true);

            // Existing products may use a type that is not in the reference list; create it so the new foreign key holds.
            migrationBuilder.Sql(
                """
                INSERT INTO catalog.product_types (id, slug, name, requires_size_chart)
                SELECT gen_random_uuid(), p.product_type, initcap(replace(p.product_type, '-', ' ')), false
                  FROM (SELECT DISTINCT product_type FROM catalog.products) p
                ON CONFLICT (slug) DO NOTHING;
                """);

            migrationBuilder.AddForeignKey(
                name: "fk_products_product_type_product_type",
                schema: "catalog",
                table: "products",
                column: "product_type",
                principalSchema: "catalog",
                principalTable: "product_types",
                principalColumn: "slug");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_products_product_type_product_type",
                schema: "catalog",
                table: "products");

            migrationBuilder.DropTable(
                name: "product_types",
                schema: "catalog");

            migrationBuilder.DropIndex(
                name: "ix_products_product_type",
                schema: "catalog",
                table: "products");

            migrationBuilder.DropIndex(
                name: "ix_products_tags",
                schema: "catalog",
                table: "products");

            migrationBuilder.DropIndex(
                name: "ix_media_purpose_status",
                schema: "catalog",
                table: "media");

            migrationBuilder.DropCheckConstraint(
                name: "ck_media_crop",
                schema: "catalog",
                table: "media");

            migrationBuilder.DropCheckConstraint(
                name: "ck_media_product",
                schema: "catalog",
                table: "media");

            migrationBuilder.DropCheckConstraint(
                name: "ck_media_purpose",
                schema: "catalog",
                table: "media");

            migrationBuilder.DropCheckConstraint(
                name: "ck_media_status",
                schema: "catalog",
                table: "media");

            migrationBuilder.DropColumn(
                name: "tags",
                schema: "catalog",
                table: "products");

            migrationBuilder.DropColumn(
                name: "content_type",
                schema: "catalog",
                table: "media");

            migrationBuilder.DropColumn(
                name: "created_at",
                schema: "catalog",
                table: "media");

            migrationBuilder.DropColumn(
                name: "crop",
                schema: "catalog",
                table: "media");

            migrationBuilder.DropColumn(
                name: "failure_reason",
                schema: "catalog",
                table: "media");

            migrationBuilder.DropColumn(
                name: "file_name",
                schema: "catalog",
                table: "media");

            migrationBuilder.DropColumn(
                name: "purpose",
                schema: "catalog",
                table: "media");

            migrationBuilder.DropColumn(
                name: "size_bytes",
                schema: "catalog",
                table: "media");

            migrationBuilder.AlterColumn<string>(
                name: "product_type",
                schema: "catalog",
                table: "products",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(50)");

            migrationBuilder.AlterColumn<Guid>(
                name: "product_id",
                schema: "catalog",
                table: "media",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_media_status",
                schema: "catalog",
                table: "media",
                sql: "status IN ('uploading','processing','ready','failed')");
        }
    }
}
