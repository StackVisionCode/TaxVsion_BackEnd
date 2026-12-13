using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Customer.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerErasureAndPrivacyRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AnonymizedAtUtc",
                table: "Customers",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "AnonymizedByUserId",
                table: "Customers",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "CustomerErasures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    PrivacyRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Attempt = table.Column<int>(type: "int", nullable: false),
                    LastAttemptAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastAcknowledgedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerErasures", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "PrivacyRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Details = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    ReceivedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    DueOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Response = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    RespondedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RespondedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ErasureId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PrivacyRequests", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "PrivacySettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    RequestDeadlineDays = table.Column<int>(type: "int", nullable: false),
                    ReturnRetentionYears = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PrivacySettings", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "CustomerErasureSteps",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ErasureId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Service = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AnonymizedRecords = table.Column<long>(type: "bigint", nullable: false),
                    DeletedRecords = table.Column<long>(type: "bigint", nullable: false),
                    DeletedFiles = table.Column<int>(type: "int", nullable: false),
                    Retained = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerErasureSteps", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustomerErasureSteps_CustomerErasures_ErasureId",
                        column: x => x.ErasureId,
                        principalTable: "CustomerErasures",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.InsertData(
                table: "PrivacySettings",
                columns: new[] { "Id", "RequestDeadlineDays", "ReturnRetentionYears", "UpdatedAtUtc" },
                values: new object[] { 1, 45, 3, null }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CustomerErasures_TenantId_CustomerId_RequestedAtUtc",
                table: "CustomerErasures",
                columns: new[] { "TenantId", "CustomerId", "RequestedAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CustomerErasureSteps_ErasureId_Service",
                table: "CustomerErasureSteps",
                columns: new[] { "ErasureId", "Service" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_PrivacyRequests_TenantId_CustomerId",
                table: "PrivacyRequests",
                columns: new[] { "TenantId", "CustomerId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PrivacyRequests_TenantId_Status_DueOn",
                table: "PrivacyRequests",
                columns: new[] { "TenantId", "Status", "DueOn" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "CustomerErasureSteps");

            migrationBuilder.DropTable(name: "PrivacyRequests");

            migrationBuilder.DropTable(name: "PrivacySettings");

            migrationBuilder.DropTable(name: "CustomerErasures");

            migrationBuilder.DropColumn(name: "AnonymizedAtUtc", table: "Customers");

            migrationBuilder.DropColumn(name: "AnonymizedByUserId", table: "Customers");
        }
    }
}
