using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StyleStore.Migrations.Migrations
{
    /// <inheritdoc />
    public partial class ShippingPincodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "shipping");

            migrationBuilder.CreateTable(
                name: "pincodes",
                schema: "shipping",
                columns: table => new
                {
                    pincode = table.Column<string>(type: "char(6)", nullable: false),
                    city = table.Column<string>(type: "text", nullable: true),
                    state_code = table.Column<string>(type: "char(2)", nullable: true),
                    serviceable = table.Column<bool>(type: "boolean", nullable: false),
                    cod = table.Column<bool>(type: "boolean", nullable: false),
                    eta_days_min = table.Column<int>(type: "integer", nullable: true),
                    eta_days_max = table.Column<int>(type: "integer", nullable: true),
                    rto_rate = table.Column<decimal>(type: "numeric(5,2)", nullable: true),
                    refreshed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pincodes", x => x.pincode);
                    table.CheckConstraint("ck_pincodes_eta", "eta_days_min IS NULL OR eta_days_max IS NULL OR eta_days_min <= eta_days_max");
                    table.CheckConstraint("ck_pincodes_pincode", "pincode ~ '^[1-9][0-9]{5}$'");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pincodes",
                schema: "shipping");
        }
    }
}
