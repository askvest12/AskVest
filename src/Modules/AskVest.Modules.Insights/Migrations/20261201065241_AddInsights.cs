using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AskVest.Modules.Insights.Migrations
{
    /// <inheritdoc />
    public partial class AddInsights : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "insights");

            // The history table must exist before ProvisionSchema grants SELECT on it;
            // EF creates it lazily at the first history insert, which is too late.
            migrationBuilder.Sql("""
                CREATE TABLE IF NOT EXISTS insights.__ef_migrations_history (
                    "MigrationId" character varying(150) NOT NULL,
                    "ProductVersion" character varying(32) NOT NULL,
                    CONSTRAINT "__ef_migrations_history_pkey" PRIMARY KEY ("MigrationId")
                );
                """);

            AskVest.Platform.SchemaAccess.ProvisionSchema(migrationBuilder, "insights", "__ef_migrations_history");

            migrationBuilder.CreateTable(
                name: "insights",
                schema: "insights",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    label = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    headline = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    headline_key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    summary = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    image_link = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    source_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    source_link = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    source_ref = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    percent_move = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    instrument_ids = table.Column<List<string>>(type: "text[]", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_insights", x => x.id);
                    table.CheckConstraint("ck_insights_fact_source", "label <> 'fact' OR source_link IS NOT NULL");
                    table.CheckConstraint("ck_insights_kind", "kind IN ('earnings', 'price_move', 'dividend', 'other')");
                    table.CheckConstraint("ck_insights_label", "label IN ('fact', 'interpretation')");
                    table.CheckConstraint("ck_insights_status", "status IN ('published', 'unpublished')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_insights_source_ref",
                schema: "insights",
                table: "insights",
                column: "source_ref",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_insights_status_published_at",
                schema: "insights",
                table: "insights",
                columns: new[] { "status", "published_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "insights",
                schema: "insights");
        }
    }
}
