using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AskVest.Modules.Practice.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderRealizedGain : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "realized_gain",
                schema: "practice",
                table: "practice_orders",
                type: "numeric(38,18)",
                precision: 38,
                scale: 18,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "realized_gain",
                schema: "practice",
                table: "practice_orders");
        }
    }
}
