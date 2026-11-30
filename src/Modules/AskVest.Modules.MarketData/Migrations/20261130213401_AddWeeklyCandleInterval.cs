using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AskVest.Modules.MarketData.Migrations
{
    /// <inheritdoc />
    public partial class AddWeeklyCandleInterval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_candles_interval",
                schema: "marketdata",
                table: "candles");

            migrationBuilder.AddCheckConstraint(
                name: "ck_candles_interval",
                schema: "marketdata",
                table: "candles",
                sql: "interval IN ('15m', '1h', '1d', '1wk')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_candles_interval",
                schema: "marketdata",
                table: "candles");

            migrationBuilder.AddCheckConstraint(
                name: "ck_candles_interval",
                schema: "marketdata",
                table: "candles",
                sql: "interval IN ('15m', '1h', '1d')");
        }
    }
}
