using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Customer.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EncryptDateOfBirth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "DateOfBirthCipher",
                table: "Customers",
                type: "varbinary(256)",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "DateOfBirthIndex",
                table: "Customers",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true
            );

            migrationBuilder.AddColumn<byte[]>(
                name: "DateOfBirthCipher",
                table: "CustomerRelations",
                type: "varbinary(256)",
                nullable: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_Customers_TenantId_DateOfBirthIndex",
                table: "Customers",
                columns: new[] { "TenantId", "DateOfBirthIndex" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_Customers_TenantId_DateOfBirthIndex", table: "Customers");

            migrationBuilder.DropColumn(name: "DateOfBirthCipher", table: "Customers");

            migrationBuilder.DropColumn(name: "DateOfBirthIndex", table: "Customers");

            migrationBuilder.DropColumn(name: "DateOfBirthCipher", table: "CustomerRelations");
        }
    }
}
