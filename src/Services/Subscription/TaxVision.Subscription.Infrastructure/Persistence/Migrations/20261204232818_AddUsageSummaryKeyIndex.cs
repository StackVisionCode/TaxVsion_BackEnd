using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Subscription.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUsageSummaryKeyIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder
                .CreateIndex(
                    name: "IX_TenantUsageSummaries_Key_TenantId_PeriodStartUtc",
                    table: "TenantUsageSummaries",
                    columns: new[] { "Key", "TenantId", "PeriodStartUtc" }
                )
                .Annotation("SqlServer:Include", new[] { "Used" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TenantUsageSummaries_Key_TenantId_PeriodStartUtc",
                table: "TenantUsageSummaries"
            );
        }
    }
}
