using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.FinancialInsights.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStatementDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AccountLast4",
                table: "ImportDocuments",
                type: "nvarchar(4)",
                maxLength: 4,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "AccountType",
                table: "ImportDocuments",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "InstitutionName",
                table: "ImportDocuments",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: true
            );

            migrationBuilder.AddColumn<DateOnly>(
                name: "StatementEnd",
                table: "ImportDocuments",
                type: "date",
                nullable: true
            );

            migrationBuilder.AddColumn<DateOnly>(
                name: "StatementStart",
                table: "ImportDocuments",
                type: "date",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "AccountLast4", table: "ImportDocuments");

            migrationBuilder.DropColumn(name: "AccountType", table: "ImportDocuments");

            migrationBuilder.DropColumn(name: "InstitutionName", table: "ImportDocuments");

            migrationBuilder.DropColumn(name: "StatementEnd", table: "ImportDocuments");

            migrationBuilder.DropColumn(name: "StatementStart", table: "ImportDocuments");
        }
    }
}
