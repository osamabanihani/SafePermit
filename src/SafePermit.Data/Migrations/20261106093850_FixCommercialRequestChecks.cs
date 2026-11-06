using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SafePermit.Data.Migrations
{
    /// <inheritdoc />
    public partial class FixCommercialRequestChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_commercial_requests_kind",
                table: "commercial_requests");

            migrationBuilder.AddCheckConstraint(
                name: "CK_commercial_requests_kind",
                table: "commercial_requests",
                sql: "[kind] IN (N'DEMO', N'QUOTATION', N'RENEWAL')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_commercial_requests_kind_fields",
                table: "commercial_requests",
                sql: "([kind] = N'DEMO' AND [contact_name] IS NOT NULL AND [sites] IS NOT NULL AND [people] IS NOT NULL AND [consent] = 1) OR ([kind] <> N'DEMO' AND [owner_key] IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_commercial_requests_kind",
                table: "commercial_requests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_commercial_requests_kind_fields",
                table: "commercial_requests");

            migrationBuilder.AddCheckConstraint(
                name: "CK_commercial_requests_kind",
                table: "commercial_requests",
                sql: "([kind] = N'DEMO' AND [contact_name] IS NOT NULL AND [sites] IS NOT NULL AND [people] IS NOT NULL AND [consent] = 1) OR ([kind] <> N'DEMO' AND [owner_key] IS NOT NULL)");
        }
    }
}
