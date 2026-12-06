using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlatformAuditEntries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlatformAuditEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperatorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ResourceType = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ResourceId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    TargetTenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Outcome = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    TicketId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    BeforeJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    AfterJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    IsSensitiveRead = table.Column<bool>(type: "bit", nullable: false),
                    IpMasked = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    SourceService = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CorrelationId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformAuditEntries", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAuditEntries_Action_OccurredAtUtc",
                table: "PlatformAuditEntries",
                columns: new[] { "Action", "OccurredAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAuditEntries_EventId",
                table: "PlatformAuditEntries",
                column: "EventId",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAuditEntries_OccurredAtUtc",
                table: "PlatformAuditEntries",
                column: "OccurredAtUtc"
            );

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAuditEntries_OperatorUserId_OccurredAtUtc",
                table: "PlatformAuditEntries",
                columns: new[] { "OperatorUserId", "OccurredAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAuditEntries_TargetTenantId_OccurredAtUtc",
                table: "PlatformAuditEntries",
                columns: new[] { "TargetTenantId", "OccurredAtUtc" }
            );

            // Solo escritura (DV2-08): sin cambios y sin borrados de menos de 6 años desde que Auth la guardó.
            migrationBuilder.Sql(
                """
                CREATE TRIGGER TR_PlatformAuditEntries_AppendOnly ON PlatformAuditEntries
                INSTEAD OF UPDATE, DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM inserted)
                        THROW 51000, 'PlatformAuditEntries is append-only: updates are not allowed.', 1;
                    IF EXISTS (SELECT 1 FROM deleted WHERE RecordedAtUtc > DATEADD(year, -6, SYSUTCDATETIME()))
                        THROW 51001, 'PlatformAuditEntries rows are kept for 6 years.', 1;
                    DELETE entry FROM PlatformAuditEntries entry JOIN deleted d ON d.Id = entry.Id;
                END
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS TR_PlatformAuditEntries_AppendOnly;");

            migrationBuilder.DropTable(name: "PlatformAuditEntries");
        }
    }
}
