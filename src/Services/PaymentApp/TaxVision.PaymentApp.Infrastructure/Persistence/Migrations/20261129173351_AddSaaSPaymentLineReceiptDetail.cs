using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.PaymentApp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSaaSPaymentLineReceiptDetail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BillingCycle",
                table: "SaaSPaymentLines",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "Detail",
                table: "SaaSPaymentLines",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true
            );

            migrationBuilder.AddColumn<long>(
                name: "DiscountAmountCents",
                table: "SaaSPaymentLines",
                type: "bigint",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "PeriodEndUtc",
                table: "SaaSPaymentLines",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "PeriodStartUtc",
                table: "SaaSPaymentLines",
                type: "datetime2",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "BillingCycle", table: "SaaSPaymentLines");

            migrationBuilder.DropColumn(name: "Detail", table: "SaaSPaymentLines");

            migrationBuilder.DropColumn(name: "DiscountAmountCents", table: "SaaSPaymentLines");

            migrationBuilder.DropColumn(name: "PeriodEndUtc", table: "SaaSPaymentLines");

            migrationBuilder.DropColumn(name: "PeriodStartUtc", table: "SaaSPaymentLines");
        }
    }
}
