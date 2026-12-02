using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AskVest.Modules.Wallets.Migrations
{
    /// <inheritdoc />
    public partial class CryptoDepositFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "asset_contract",
                schema: "wallets",
                table: "deposits",
                type: "character varying(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "asset_symbol",
                schema: "wallets",
                table: "deposits",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "confirmations",
                schema: "wallets",
                table: "deposits",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "method",
                schema: "wallets",
                table: "deposits",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<decimal>(
                name: "rate",
                schema: "wallets",
                table: "deposits",
                type: "numeric(28,18)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "rate_source",
                schema: "wallets",
                table: "deposits",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "required_confirmations",
                schema: "wallets",
                table: "deposits",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "usd_amount",
                schema: "wallets",
                table: "deposits",
                type: "numeric(28,18)",
                nullable: true);

            migrationBuilder.Sql("UPDATE wallets.deposits SET method = 'crypto' WHERE method = '';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "asset_contract",
                schema: "wallets",
                table: "deposits");

            migrationBuilder.DropColumn(
                name: "asset_symbol",
                schema: "wallets",
                table: "deposits");

            migrationBuilder.DropColumn(
                name: "confirmations",
                schema: "wallets",
                table: "deposits");

            migrationBuilder.DropColumn(
                name: "method",
                schema: "wallets",
                table: "deposits");

            migrationBuilder.DropColumn(
                name: "rate",
                schema: "wallets",
                table: "deposits");

            migrationBuilder.DropColumn(
                name: "rate_source",
                schema: "wallets",
                table: "deposits");

            migrationBuilder.DropColumn(
                name: "required_confirmations",
                schema: "wallets",
                table: "deposits");

            migrationBuilder.DropColumn(
                name: "usd_amount",
                schema: "wallets",
                table: "deposits");
        }
    }
}
