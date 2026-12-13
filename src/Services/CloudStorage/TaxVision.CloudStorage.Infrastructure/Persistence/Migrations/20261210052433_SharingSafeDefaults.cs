using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SharingSafeDefaults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<bool>(
                name: "RequirePasswordOnLinkShares",
                table: "TenantStorageLimits",
                type: "bit",
                nullable: false,
                defaultValue: true,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: false
            );

            migrationBuilder.AlterColumn<bool>(
                name: "AllowPublicShareLinks",
                table: "TenantStorageLimits",
                type: "bit",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: true
            );

            migrationBuilder.AlterColumn<bool>(
                name: "AllowLinkOnlyExternalShares",
                table: "TenantStorageLimits",
                type: "bit",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: true
            );

            // SP-06: la contraseña en enlaces sin email pasa a ser obligatoria en todas las oficinas.
            // Los enlaces públicos y solo-enlace de las oficinas actuales se quedan como estaban (aviso aparte).
            migrationBuilder.Sql(
                "UPDATE TenantStorageLimits SET RequirePasswordOnLinkShares = 1 WHERE RequirePasswordOnLinkShares = 0;"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<bool>(
                name: "RequirePasswordOnLinkShares",
                table: "TenantStorageLimits",
                type: "bit",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: true
            );

            migrationBuilder.AlterColumn<bool>(
                name: "AllowPublicShareLinks",
                table: "TenantStorageLimits",
                type: "bit",
                nullable: false,
                defaultValue: true,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: false
            );

            migrationBuilder.AlterColumn<bool>(
                name: "AllowLinkOnlyExternalShares",
                table: "TenantStorageLimits",
                type: "bit",
                nullable: false,
                defaultValue: true,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: false
            );
        }
    }
}
