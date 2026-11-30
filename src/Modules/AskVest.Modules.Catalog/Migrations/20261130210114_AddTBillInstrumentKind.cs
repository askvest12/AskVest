using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AskVest.Modules.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class AddTBillInstrumentKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_instruments_kind",
                schema: "catalog",
                table: "instruments");

            migrationBuilder.AddCheckConstraint(
                name: "ck_instruments_kind",
                schema: "catalog",
                table: "instruments",
                sql: "kind IN ('stock', 'etf', 'tbill')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_instruments_kind",
                schema: "catalog",
                table: "instruments");

            migrationBuilder.AddCheckConstraint(
                name: "ck_instruments_kind",
                schema: "catalog",
                table: "instruments",
                sql: "kind IN ('stock', 'etf')");
        }
    }
}
