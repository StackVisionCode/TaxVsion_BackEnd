using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Notification.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDispatchEvidenceToNotificationLogs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "BrandVersion",
                table: "NotificationLogs",
                type: "bigint",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "RenderedVariables",
                table: "NotificationLogs",
                type: "nvarchar(max)",
                maxLength: 4096,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "SenderPolicy",
                table: "NotificationLogs",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "BrandVersion", table: "NotificationLogs");

            migrationBuilder.DropColumn(name: "RenderedVariables", table: "NotificationLogs");

            migrationBuilder.DropColumn(name: "SenderPolicy", table: "NotificationLogs");
        }
    }
}
