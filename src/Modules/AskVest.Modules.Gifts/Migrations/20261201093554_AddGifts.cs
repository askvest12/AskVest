using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AskVest.Modules.Gifts.Migrations
{
    /// <inheritdoc />
    public partial class AddGifts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "gifts");

            // The history table must exist before ProvisionSchema grants SELECT on it;
            // EF creates it lazily at the first history insert, which is too late.
            migrationBuilder.Sql("""
                CREATE TABLE IF NOT EXISTS gifts.__ef_migrations_history (
                    "MigrationId" character varying(150) NOT NULL,
                    "ProductVersion" character varying(32) NOT NULL,
                    CONSTRAINT "__ef_migrations_history_pkey" PRIMARY KEY ("MigrationId")
                );
                """);

            AskVest.Platform.SchemaAccess.ProvisionSchema(migrationBuilder, "gifts", "__ef_migrations_history");

            migrationBuilder.CreateTable(
                name: "gifts",
                schema: "gifts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sender_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recipient_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recipient_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    asset_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    token_id = table.Column<Guid>(type: "uuid", nullable: true),
                    instrument_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    amount = table.Column<decimal>(type: "numeric", nullable: false),
                    message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    claim_code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    claim_attempts = table.Column<int>(type: "integer", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    claimed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_gifts", x => x.id);
                    table.CheckConstraint("ck_gifts_amount", "amount > 0");
                    table.CheckConstraint("ck_gifts_kind", "kind IN ('cash', 'token')");
                    table.CheckConstraint("ck_gifts_status", "status IN ('pending', 'claimed', 'expired', 'cancelled')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_gifts_claim_code_hash",
                schema: "gifts",
                table: "gifts",
                column: "claim_code_hash");

            migrationBuilder.CreateIndex(
                name: "ix_gifts_recipient_user_id_created_at",
                schema: "gifts",
                table: "gifts",
                columns: new[] { "recipient_user_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_gifts_sender_user_id_created_at",
                schema: "gifts",
                table: "gifts",
                columns: new[] { "sender_user_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_gifts_sender_user_id_idempotency_key",
                schema: "gifts",
                table: "gifts",
                columns: new[] { "sender_user_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_gifts_status_expires_at",
                schema: "gifts",
                table: "gifts",
                columns: new[] { "status", "expires_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "gifts",
                schema: "gifts");
        }
    }
}
