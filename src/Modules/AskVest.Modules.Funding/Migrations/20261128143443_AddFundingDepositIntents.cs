using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AskVest.Modules.Funding.Migrations
{
    /// <inheritdoc />
    public partial class AddFundingDepositIntents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "deposit_intents",
                schema: "funding",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(28,8)", nullable: false),
                    provider_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    provider_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    provider_deposit_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    instruction_json = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    detail_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_deposit_intents", x => x.id);
                    table.CheckConstraint("ck_deposit_intents_amount", "amount > 0");
                    table.CheckConstraint("ck_deposit_intents_state", "state IN ('open', 'closed')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_deposit_intents_provider_reference",
                schema: "funding",
                table: "deposit_intents",
                column: "provider_reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_deposit_intents_state_updated_at",
                schema: "funding",
                table: "deposit_intents",
                columns: new[] { "state", "updated_at" });

            migrationBuilder.CreateIndex(
                name: "ix_deposit_intents_user_id_created_at",
                schema: "funding",
                table: "deposit_intents",
                columns: new[] { "user_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "deposit_intents",
                schema: "funding");
        }
    }
}
