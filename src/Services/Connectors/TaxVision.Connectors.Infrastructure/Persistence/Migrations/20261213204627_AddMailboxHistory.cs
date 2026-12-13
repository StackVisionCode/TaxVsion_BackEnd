using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Connectors.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMailboxHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MailboxHistory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Event = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MailboxHistory", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_MailboxHistory_AccountId_OccurredAtUtc",
                table: "MailboxHistory",
                columns: new[] { "AccountId", "OccurredAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_MailboxHistory_TenantId_OccurredAtUtc",
                table: "MailboxHistory",
                columns: new[] { "TenantId", "OccurredAtUtc" }
            );

            // Historial de los buzones que ya existían, reconstruido con lo que hay guardado. Sin autor: no se conoce.
            migrationBuilder.Sql(FromAuditLog);
            migrationBuilder.Sql(FirstConnection);
            migrationBuilder.Sql(LastConnection);
            migrationBuilder.Sql(CurrentLoss);
        }

        private const string FromAuditLog = """
            INSERT INTO MailboxHistory (Id, AccountId, Provider, Event, Reason, ActorUserId, OccurredAtUtc, TenantId)
            SELECT NEWID(), a.Id,
                CASE
                    WHEN l.Detail LIKE '% via Gmail%' THEN 'Gmail'
                    WHEN l.Detail LIKE '% via Graph%' THEN 'Graph'
                    WHEN l.Detail LIKE '% via manual IMAP%' THEN 'Imap'
                    ELSE a.ProviderCode
                END,
                CASE
                    WHEN l.Action = 'Disconnect' THEN 'Disconnected'
                    WHEN l.Detail LIKE 'Updated permissions%' THEN 'PermissionsUpdated'
                    WHEN ABS(DATEDIFF(MINUTE, a.CreatedAtUtc, l.Timestamp)) <= 5 THEN 'Connected'
                    ELSE 'Reconnected'
                END,
                CASE
                    WHEN l.Action <> 'Disconnect' THEN NULL
                    WHEN l.Detail LIKE 'Personal mailbox%' THEN 'OwnerLeft'
                    ELSE 'RequestedByOffice'
                END,
                NULL, l.Timestamp, a.TenantId
            FROM ProviderConnectionAuditLogs l
            JOIN TenantEmailAccounts a ON a.Id = l.AccountId
            WHERE l.Action IN ('Connect', 'Disconnect') AND l.ResultCode = 'Success';
            """;

        // La auditoría solo guarda 90 días: el alta puede ser anterior.
        private const string FirstConnection = """
            INSERT INTO MailboxHistory (Id, AccountId, Provider, Event, Reason, ActorUserId, OccurredAtUtc, TenantId)
            SELECT NEWID(), a.Id, a.ProviderCode, 'Connected', NULL, NULL, a.CreatedAtUtc, a.TenantId
            FROM TenantEmailAccounts a
            WHERE a.ConnectedAtUtc IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM MailboxHistory h WHERE h.AccountId = a.Id AND h.Event = 'Connected');
            """;

        private const string LastConnection = """
            INSERT INTO MailboxHistory (Id, AccountId, Provider, Event, Reason, ActorUserId, OccurredAtUtc, TenantId)
            SELECT NEWID(), a.Id, a.ProviderCode, 'Reconnected', NULL, NULL, a.ConnectedAtUtc, a.TenantId
            FROM TenantEmailAccounts a
            WHERE a.ConnectedAtUtc IS NOT NULL
                AND NOT EXISTS (
                    SELECT 1 FROM MailboxHistory h
                    WHERE h.AccountId = a.Id
                        AND h.Event <> 'Disconnected'
                        AND ABS(DATEDIFF(MINUTE, h.OccurredAtUtc, a.ConnectedAtUtc)) <= 5);
            """;

        private const string CurrentLoss = """
            INSERT INTO MailboxHistory (Id, AccountId, Provider, Event, Reason, ActorUserId, OccurredAtUtc, TenantId)
            SELECT NEWID(), a.Id, a.ProviderCode,
                CASE WHEN a.Status = 'Error' THEN 'ConnectionLost' ELSE 'Disconnected' END,
                CASE
                    WHEN a.Status = 'Disconnected' THEN NULL
                    WHEN a.ProviderCode = 'Imap' THEN 'PasswordRejected'
                    WHEN EXISTS (SELECT 1 FROM OAuthConnections c WHERE c.AccountId = a.Id AND c.Status <> 'Active')
                        THEN 'ProviderRejected'
                    ELSE 'NotificationsFailed'
                END,
                NULL, a.LastActivityAtUtc, a.TenantId
            FROM TenantEmailAccounts a
            WHERE a.ConnectedAtUtc IS NOT NULL
                AND a.Status IN ('Error', 'Disconnected')
                AND NOT EXISTS (
                    SELECT 1 FROM MailboxHistory h
                    WHERE h.AccountId = a.Id
                        AND h.Event = CASE WHEN a.Status = 'Error' THEN 'ConnectionLost' ELSE 'Disconnected' END
                        AND h.OccurredAtUtc >= a.ConnectedAtUtc);
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "MailboxHistory");
        }
    }
}
