using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace StyleStore.Migrations.Migrations
{
    /// <inheritdoc />
    public partial class AddSearchSynonyms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "search_synonyms",
                schema: "catalog",
                columns: table => new
                {
                    term = table.Column<string>(type: "text", nullable: false),
                    synonym = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_search_synonyms", x => new { x.term, x.synonym });
                    table.CheckConstraint("ck_search_synonyms_form", "term = lower(term) AND synonym = lower(synonym) AND term <> synonym");
                });

            migrationBuilder.InsertData(
                schema: "catalog",
                table: "search_synonyms",
                columns: new[] { "synonym", "term" },
                values: new object[,]
                {
                    { "chinos", "chino" },
                    { "denim", "jeans" },
                    { "trousers", "pant" },
                    { "trousers", "pants" },
                    { "shoes", "shoe" },
                    { "sneakers", "sneaker" },
                    { "t-shirt", "tee" },
                    { "tshirt", "tee" },
                    { "trousers", "trouser" }
                });

            migrationBuilder.CreateIndex(
                name: "ix_search_synonyms_synonym",
                schema: "catalog",
                table: "search_synonyms",
                column: "synonym");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "search_synonyms",
                schema: "catalog");
        }
    }
}
