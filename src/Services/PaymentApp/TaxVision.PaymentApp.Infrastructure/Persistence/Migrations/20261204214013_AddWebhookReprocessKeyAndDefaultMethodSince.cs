using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.PaymentApp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWebhookReprocessKeyAndDefaultMethodSince : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastOperatorActionKey",
                table: "WebhookEvents",
                type: "nvarchar(80)",
                maxLength: 80,
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "DefaultSinceUtc",
                table: "TenantSavedPaymentMethods",
                type: "datetime2",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "LastOperatorActionKey", table: "WebhookEvents");

            migrationBuilder.DropColumn(name: "DefaultSinceUtc", table: "TenantSavedPaymentMethods");
        }
    }
}
