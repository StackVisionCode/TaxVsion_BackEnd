using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Subscription.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTrialExpiredClosureDays : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "TrialExpiredClosureDays",
                table: "PlatformCommercialSettings",
                type: "int",
                nullable: false,
                defaultValue: 30
            );

            migrationBuilder.UpdateData(
                table: "PlatformCommercialSettings",
                keyColumn: "Id",
                keyValue: new Guid("c4000000-0000-0000-0000-000000000017"),
                column: "TrialExpiredClosureDays",
                value: 30
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "TrialExpiredClosureDays", table: "PlatformCommercialSettings");
        }
    }
}
