using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AskVest.Modules.Trading.Migrations
{
    /// <inheritdoc />
    public partial class AddTradingSwitchesAndFindings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "reconciliation_findings",
                schema: "trading",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    asset_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    gateway_amount = table.Column<decimal>(type: "numeric(28,18)", nullable: false),
                    local_amount = table.Column<decimal>(type: "numeric(28,18)", nullable: false),
                    delta = table.Column<decimal>(type: "numeric(28,18)", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reconciliation_findings", x => x.id);
                    table.CheckConstraint("ck_reconciliation_findings_kind", "kind IN ('position', 'cash')");
                });

            migrationBuilder.CreateTable(
                name: "trading_switches",
                schema: "trading",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    instrument_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    reason = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    engaged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_trading_switches", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_reconciliation_findings_created_at_id",
                schema: "trading",
                table: "reconciliation_findings",
                columns: new[] { "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_trading_switches_instrument_id_released_at",
                schema: "trading",
                table: "trading_switches",
                columns: new[] { "instrument_id", "released_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reconciliation_findings",
                schema: "trading");

            migrationBuilder.DropTable(
                name: "trading_switches",
                schema: "trading");
        }
    }
}
