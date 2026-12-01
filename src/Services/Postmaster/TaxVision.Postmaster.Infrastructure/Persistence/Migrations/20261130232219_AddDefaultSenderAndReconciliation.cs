using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Postmaster.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDefaultSenderAndReconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContactEmail",
                table: "TenantDirectory",
                type: "nvarchar(254)",
                maxLength: 254,
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ReconciledAtUtc",
                table: "SentMessages",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<bool>(
                name: "IsDefaultSender",
                table: "ConnectedMailboxes",
                type: "bit",
                nullable: false,
                defaultValue: false
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "ContactEmail", table: "TenantDirectory");

            migrationBuilder.DropColumn(name: "ReconciledAtUtc", table: "SentMessages");

            migrationBuilder.DropColumn(name: "IsDefaultSender", table: "ConnectedMailboxes");
        }
    }
}
