using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLegalHoldOrigin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LegalHoldOrigin",
                table: "Files",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true
            );

            // PC-05: origen de los holds vigentes. DMCA abierto → Dmca; bloqueado por moderación → TaxOffix.
            // El resto queda null (cuenta como de la oficina). sp_executesql: la columna nace en este lote.
            migrationBuilder.Sql(
                """
                EXEC sp_executesql N'
                UPDATE f SET f.LegalHoldOrigin = N''Dmca''
                FROM Files f
                WHERE f.IsLegalHeld = 1 AND f.LegalHoldOrigin IS NULL
                  AND EXISTS (SELECT 1 FROM CloudStorageDmcaNotices n
                              WHERE n.TenantId = f.TenantId AND n.FileId = f.Id
                                AND n.Status IN (N''Received'', N''CounterNoticeSubmitted''));
                UPDATE Files SET LegalHoldOrigin = N''TaxOffix''
                WHERE IsLegalHeld = 1 AND LegalHoldOrigin IS NULL AND Status = N''BlockedByPolicy'';'
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "LegalHoldOrigin", table: "Files");
        }
    }
}
