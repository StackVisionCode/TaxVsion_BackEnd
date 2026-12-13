using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PauseCloudConnectionsAndAppFolderScopes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "GrantedScopes",
                table: "TenantCloudConnections",
                type: "nvarchar(512)",
                maxLength: 512,
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ReconnectNoticeSentAtUtc",
                table: "TenantCloudConnections",
                type: "datetime2",
                nullable: true
            );

            // D-93: las conexiones ya marcadas porque quien las conectó se fue dejan de copiar (solo el estado).
            migrationBuilder.Sql(
                "UPDATE TenantCloudConnections SET State = 'Paused', StateReason = 'ConnectorLeft' "
                    + "WHERE State = 'Active' AND ReviewRequiredAtUtc IS NOT NULL;"
            );

            // CN-11: "Use cloud storage for new files" hacía lo mismo que "Use both".
            migrationBuilder.Sql("UPDATE TenantStoragePolicies SET Mode = 'both' WHERE Mode = 'primary';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // El modo "both" no vuelve a "primary": hacen lo mismo.
            migrationBuilder.Sql(
                "UPDATE TenantCloudConnections SET State = 'Active', StateReason = NULL WHERE State = 'Paused';"
            );

            migrationBuilder.DropColumn(name: "GrantedScopes", table: "TenantCloudConnections");

            migrationBuilder.DropColumn(name: "ReconnectNoticeSentAtUtc", table: "TenantCloudConnections");
        }
    }
}
