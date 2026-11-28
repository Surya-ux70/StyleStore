using System;
using System.Net;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StyleStore.Migrations.Migrations
{
    /// <inheritdoc />
    public partial class AdminTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "admin_users",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    password_hash = table.Column<string>(type: "text", nullable: true),
                    role = table.Column<string>(type: "text", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    totp_secret = table.Column<byte[]>(type: "bytea", nullable: true),
                    totp_confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    totp_last_step = table.Column<long>(type: "bigint", nullable: true),
                    failed_attempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    locked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    last_login_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    password_changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_users", x => x.id);
                    table.CheckConstraint("ck_admin_users_email", "email = lower(email)");
                    table.CheckConstraint("ck_admin_users_failed_attempts", "failed_attempts >= 0");
                    table.CheckConstraint("ck_admin_users_role", "role IN ('owner','merchandiser','fulfilment','support')");
                });

            migrationBuilder.CreateTable(
                name: "admin_devices",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    admin_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    first_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    user_agent = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_devices", x => x.id);
                    table.ForeignKey(
                        name: "fk_admin_devices_admin_users_admin_user_id",
                        column: x => x.admin_user_id,
                        principalSchema: "identity",
                        principalTable: "admin_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "admin_login_challenges",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    admin_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    pending_totp_secret = table.Column<byte[]>(type: "bytea", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    ip = table.Column<IPAddress>(type: "inet", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_login_challenges", x => x.id);
                    table.CheckConstraint("ck_admin_login_challenges_attempts", "attempts >= 0");
                    table.ForeignKey(
                        name: "fk_admin_login_challenges_admin_users_admin_user_id",
                        column: x => x.admin_user_id,
                        principalSchema: "identity",
                        principalTable: "admin_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "admin_password_tokens",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    admin_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    purpose = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_password_tokens", x => x.id);
                    table.CheckConstraint("ck_admin_password_tokens_purpose", "purpose IN ('reset','invite')");
                    table.ForeignKey(
                        name: "fk_admin_password_tokens_admin_users_admin_user_id",
                        column: x => x.admin_user_id,
                        principalSchema: "identity",
                        principalTable: "admin_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "admin_recovery_codes",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    admin_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_recovery_codes", x => x.id);
                    table.ForeignKey(
                        name: "fk_admin_recovery_codes_admin_users_admin_user_id",
                        column: x => x.admin_user_id,
                        principalSchema: "identity",
                        principalTable: "admin_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "admin_sessions",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    admin_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ip = table.Column<IPAddress>(type: "inet", nullable: true),
                    user_agent = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_sessions", x => x.id);
                    table.ForeignKey(
                        name: "fk_admin_sessions_admin_users_admin_user_id",
                        column: x => x.admin_user_id,
                        principalSchema: "identity",
                        principalTable: "admin_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_admin_devices_admin_user_id_device_hash",
                schema: "identity",
                table: "admin_devices",
                columns: new[] { "admin_user_id", "device_hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_admin_login_challenges_admin_user_id",
                schema: "identity",
                table: "admin_login_challenges",
                column: "admin_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_admin_login_challenges_token_hash",
                schema: "identity",
                table: "admin_login_challenges",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_admin_password_tokens_admin_user_id",
                schema: "identity",
                table: "admin_password_tokens",
                column: "admin_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_admin_password_tokens_token_hash",
                schema: "identity",
                table: "admin_password_tokens",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_admin_recovery_codes_admin_user_id",
                schema: "identity",
                table: "admin_recovery_codes",
                column: "admin_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_admin_recovery_codes_code_hash",
                schema: "identity",
                table: "admin_recovery_codes",
                column: "code_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_admin_sessions_admin_user_id",
                schema: "identity",
                table: "admin_sessions",
                column: "admin_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_admin_sessions_token_hash",
                schema: "identity",
                table: "admin_sessions",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_admin_users_email",
                schema: "identity",
                table: "admin_users",
                column: "email",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "admin_devices",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "admin_login_challenges",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "admin_password_tokens",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "admin_recovery_codes",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "admin_sessions",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "admin_users",
                schema: "identity");
        }
    }
}
