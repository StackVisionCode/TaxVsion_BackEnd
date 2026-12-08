using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Billing.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TrackInvoicePdfVersionAndFailure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "PdfFailedAtUtc",
                schema: "billing",
                table: "Invoices",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "PdfKey",
                schema: "billing",
                table: "Invoices",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "PdfFailedAtUtc", schema: "billing", table: "Invoices");

            migrationBuilder.DropColumn(name: "PdfKey", schema: "billing", table: "Invoices");
        }
    }
}
