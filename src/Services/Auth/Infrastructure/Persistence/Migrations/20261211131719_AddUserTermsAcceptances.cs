using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUserTermsAcceptances : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UserTermsAcceptances",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorType = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    TermsVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TermsVersion = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ContentHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Locale = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    AcceptedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IpAddress = table.Column<string>(type: "nvarchar(45)", maxLength: 45, nullable: true),
                    UserAgent = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true),
                    DeviceName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    TenantPurgedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserTermsAcceptances", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_UserTermsAcceptances_TenantId_UserId_TermsVersionId",
                table: "UserTermsAcceptances",
                columns: new[] { "TenantId", "UserId", "TermsVersionId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_UserTermsAcceptances_TenantPurgedAtUtc",
                table: "UserTermsAcceptances",
                column: "TenantPurgedAtUtc",
                filter: "[TenantPurgedAtUtc] IS NOT NULL"
            );

            migrationBuilder.CreateIndex(
                name: "IX_UserTermsAcceptances_TermsVersionId",
                table: "UserTermsAcceptances",
                column: "TermsVersionId"
            );

            // F0-18: solo agregar. CP-19 es la única excepción: marcar la purga de la oficina y quitar IP y equipo.
            migrationBuilder.Sql(
                """
                CREATE TRIGGER TR_UserTermsAcceptances_AppendOnly ON UserTermsAcceptances
                AFTER UPDATE, DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted d WHERE NOT EXISTS (SELECT 1 FROM inserted i WHERE i.Id = d.Id))
                        THROW 51000, 'UserTermsAcceptances is append-only: rows are never deleted.', 1;
                    IF EXISTS (
                        SELECT 1 FROM inserted i JOIN deleted d ON d.Id = i.Id
                        WHERE NOT EXISTS (
                            SELECT i.TenantId, i.UserId, i.ActorType, i.Kind, i.TermsVersionId, i.TermsVersion,
                                i.ContentHash, i.Locale, i.AcceptedAtUtc, i.SessionId
                            INTERSECT
                            SELECT d.TenantId, d.UserId, d.ActorType, d.Kind, d.TermsVersionId, d.TermsVersion,
                                d.ContentHash, d.Locale, d.AcceptedAtUtc, d.SessionId))
                        THROW 51000, 'UserTermsAcceptances is append-only: the proof is never edited.', 1;
                    IF EXISTS (
                        SELECT 1 FROM inserted i JOIN deleted d ON d.Id = i.Id
                        WHERE NOT EXISTS (
                            SELECT i.IpAddress, i.UserAgent, i.DeviceName
                            INTERSECT
                            SELECT d.IpAddress, d.UserAgent, d.DeviceName)
                        AND (d.TenantPurgedAtUtc IS NULL
                            OR i.IpAddress IS NOT NULL OR i.UserAgent IS NOT NULL OR i.DeviceName IS NOT NULL))
                        THROW 51000, 'UserTermsAcceptances: IP and device are only removed after the office is purged.', 1;
                END
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS TR_UserTermsAcceptances_AppendOnly;");

            migrationBuilder.DropTable(name: "UserTermsAcceptances");
        }
    }
}
