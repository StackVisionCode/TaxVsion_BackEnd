using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Connectors.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMailboxCapacityLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EntitlementValuesJson",
                table: "TenantPlanCodeProjections",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "{}"
            );

            migrationBuilder.CreateTable(
                name: "QuotaCounters",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    PeriodKey = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Used = table.Column<long>(type: "bigint", nullable: false),
                    Reserved = table.Column<long>(type: "bigint", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_QuotaCounters",
                        x => new
                        {
                            x.TenantId,
                            x.Key,
                            x.PeriodKey,
                        }
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "QuotaReservations",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    OperationId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    PeriodKey = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    CommittedAmount = table.Column<long>(type: "bigint", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_QuotaReservations",
                        x => new
                        {
                            x.TenantId,
                            x.Key,
                            x.OperationId,
                        }
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_QuotaReservations_Status_ExpiresAtUtc",
                table: "QuotaReservations",
                columns: new[] { "Status", "ExpiresAtUtc" }
            );

            // COM-011: contador inicial con los buzones que ya existen (todo lo que no está desconectado).
            // Una unidad confirmada por buzón, con su id como operación (la primera conexión).
            migrationBuilder.Sql(
                """
                INSERT INTO [QuotaReservations] ([TenantId], [Key], [OperationId], [PeriodKey], [Amount], [CommittedAmount], [Status], [ExpiresAtUtc], [CreatedAtUtc], [ClosedAtUtc])
                SELECT a.[TenantId], N'email.max_connected_mailboxes', LOWER(CONVERT(nvarchar(36), a.[Id])), N'ongoing', 1, 1, N'Committed', NULL, SYSUTCDATETIME(), SYSUTCDATETIME()
                FROM [TenantEmailAccounts] a
                WHERE a.[Status] <> N'Disconnected';

                INSERT INTO [QuotaCounters] ([TenantId], [Key], [PeriodKey], [Used], [Reserved], [Sequence], [UpdatedAtUtc])
                SELECT r.[TenantId], r.[Key], r.[PeriodKey], COUNT_BIG(*), 0, 1, SYSUTCDATETIME()
                FROM [QuotaReservations] r
                WHERE r.[Key] = N'email.max_connected_mailboxes'
                GROUP BY r.[TenantId], r.[Key], r.[PeriodKey];
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "QuotaCounters");

            migrationBuilder.DropTable(name: "QuotaReservations");

            migrationBuilder.DropColumn(name: "EntitlementValuesJson", table: "TenantPlanCodeProjections");
        }
    }
}
