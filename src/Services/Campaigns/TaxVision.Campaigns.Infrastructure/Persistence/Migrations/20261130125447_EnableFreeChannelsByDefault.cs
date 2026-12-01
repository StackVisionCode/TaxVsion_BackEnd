using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Campaigns.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EnableFreeChannelsByDefault : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<bool>(
                name: "PushEnabled",
                table: "FreeChannelPolicies",
                type: "bit",
                nullable: false,
                defaultValue: true,
                oldClrType: typeof(bool),
                oldType: "bit"
            );

            migrationBuilder.AlterColumn<bool>(
                name: "InAppEnabled",
                table: "FreeChannelPolicies",
                type: "bit",
                nullable: false,
                defaultValue: true,
                oldClrType: typeof(bool),
                oldType: "bit"
            );

            // La fila de política que ya exista pasa a encendida (las columnas ya existen: no hace falta sp_executesql).
            migrationBuilder.Sql(
                "UPDATE [FreeChannelPolicies] SET [PushEnabled] = 1, [InAppEnabled] = 1 "
                    + "WHERE [Id] = 'f7ee0c4a-5b1e-4c0d-9a77-00000000f7ee';"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE [FreeChannelPolicies] SET [PushEnabled] = 0, [InAppEnabled] = 0 "
                    + "WHERE [Id] = 'f7ee0c4a-5b1e-4c0d-9a77-00000000f7ee';"
            );

            migrationBuilder.AlterColumn<bool>(
                name: "PushEnabled",
                table: "FreeChannelPolicies",
                type: "bit",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: true
            );

            migrationBuilder.AlterColumn<bool>(
                name: "InAppEnabled",
                table: "FreeChannelPolicies",
                type: "bit",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: true
            );
        }
    }
}
