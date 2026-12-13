using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Reminder.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReminderCustomerId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CustomerId",
                table: "Reminders",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_Reminders_TenantId_CustomerId",
                table: "Reminders",
                columns: new[] { "TenantId", "CustomerId" },
                filter: "[CustomerId] IS NOT NULL"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_Reminders_TenantId_CustomerId", table: "Reminders");

            migrationBuilder.DropColumn(name: "CustomerId", table: "Reminders");
        }
    }
}
