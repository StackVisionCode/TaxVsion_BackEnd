using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HardenMfaVerification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "RecoveryCodes",
                type: "rowversion",
                rowVersion: true,
                nullable: true
            );

            migrationBuilder.AddColumn<long>(name: "LastTotpStep", table: "MfaMethods", type: "bigint", nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "MfaMethods",
                type: "rowversion",
                rowVersion: true,
                nullable: true
            );

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "MfaChallenges",
                type: "rowversion",
                rowVersion: true,
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "RowVersion", table: "RecoveryCodes");

            migrationBuilder.DropColumn(name: "LastTotpStep", table: "MfaMethods");

            migrationBuilder.DropColumn(name: "RowVersion", table: "MfaMethods");

            migrationBuilder.DropColumn(name: "RowVersion", table: "MfaChallenges");
        }
    }
}
