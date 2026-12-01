using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AskVest.Modules.Compliance.Migrations
{
    /// <inheritdoc />
    public partial class ConsentRecordsAppendOnly : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // consent_records are append only for the application role: a
            // consent cannot be edited or removed once recorded.
            AskVest.Platform.SchemaAccess.RestrictToAppendOnly(migrationBuilder, "compliance", "consent_records");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "GRANT UPDATE, DELETE ON compliance.consent_records TO askvest_app;",
                suppressTransaction: false);
        }
    }
}
