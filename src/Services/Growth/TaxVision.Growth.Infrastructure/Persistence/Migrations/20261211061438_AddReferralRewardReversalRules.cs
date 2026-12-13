using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Growth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReferralRewardReversalRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "GrantedAtUtc",
                schema: "referrals",
                table: "ReferralRewardCases",
                type: "datetime2(7)",
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "ReversalAttempts",
                schema: "referrals",
                table: "ReferralRewardCases",
                type: "int",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ReversalRequestedAtUtc",
                schema: "referrals",
                table: "ReferralRewardCases",
                type: "datetime2(7)",
                nullable: true
            );

            // Premios ya acreditados: la ventana corre desde su crédito; las reversas en curso, desde su último cambio.
            migrationBuilder.Sql(
                @"UPDATE rc SET GrantedAtUtc = rb.CreditedAtUtc
FROM [referrals].[ReferralRewardCases] rc
INNER JOIN [referrals].[ReferrerBenefits] rb ON rb.RewardCaseId = rc.Id
WHERE rc.GrantedAtUtc IS NULL;"
            );
            migrationBuilder.Sql(
                @"UPDATE [referrals].[ReferralRewardCases] SET ReversalRequestedAtUtc = UpdatedAtUtc
WHERE ReversalRequestedAtUtc IS NULL AND Status IN ('ClawbackPending', 'Reversed');"
            );

            migrationBuilder.CreateTable(
                name: "ReferralReversalSettings",
                schema: "referrals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReversalWindowDays = table.Column<int>(type: "int", nullable: false),
                    MaxReversalAttempts = table.Column<int>(type: "int", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(7)", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReferralReversalSettings", x => x.Id);
                }
            );

            migrationBuilder.InsertData(
                schema: "referrals",
                table: "ReferralReversalSettings",
                columns: new[] { "Id", "MaxReversalAttempts", "ReversalWindowDays", "UpdatedAtUtc", "UpdatedByUserId" },
                values: new object[]
                {
                    new Guid("6b2f3c1e-5d0a-4a8e-9f3b-2c7d1e8a4b60"),
                    3,
                    60,
                    new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc),
                    new Guid("00000000-0000-0000-0000-000000000000"),
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "ReferralReversalSettings", schema: "referrals");

            migrationBuilder.DropColumn(name: "GrantedAtUtc", schema: "referrals", table: "ReferralRewardCases");

            migrationBuilder.DropColumn(name: "ReversalAttempts", schema: "referrals", table: "ReferralRewardCases");

            migrationBuilder.DropColumn(
                name: "ReversalRequestedAtUtc",
                schema: "referrals",
                table: "ReferralRewardCases"
            );
        }
    }
}
