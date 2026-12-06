using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.PaymentApp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOperatorActionKeyAndWebhookStatusIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastOperatorActionKey",
                table: "SaaSPayments",
                type: "nvarchar(80)",
                maxLength: 80,
                nullable: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_WebhookEvents_Status_ReceivedAtUtc",
                table: "WebhookEvents",
                columns: new[] { "Status", "ReceivedAtUtc" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_WebhookEvents_Status_ReceivedAtUtc", table: "WebhookEvents");

            migrationBuilder.DropColumn(name: "LastOperatorActionKey", table: "SaaSPayments");
        }
    }
}
