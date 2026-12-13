using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Wallet.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFundingReversalAndRewardBalance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(name: "CK_Wallets_Balances", table: "Wallets");

            migrationBuilder.AddColumn<bool>(
                name: "FrozenForNegativeBalance",
                table: "Wallets",
                type: "bit",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddColumn<long>(
                name: "RewardMicros",
                table: "Wallets",
                type: "bigint",
                nullable: false,
                defaultValue: 0L
            );

            migrationBuilder.AddColumn<long>(
                name: "DisputeVersion",
                table: "FundingCredits",
                type: "bigint",
                nullable: false,
                defaultValue: 0L
            );

            migrationBuilder.AddColumn<long>(
                name: "DisputedMicros",
                table: "FundingCredits",
                type: "bigint",
                nullable: false,
                defaultValue: 0L
            );

            migrationBuilder.AddColumn<long>(
                name: "RefundedMicros",
                table: "FundingCredits",
                type: "bigint",
                nullable: false,
                defaultValue: 0L
            );

            // Premios sin gastar de lo ya acreditado, por lo bajo: a lo acreditado se le resta todo lo gastado.
            migrationBuilder.Sql(
                "EXEC(N'UPDATE w SET RewardMicros = CASE WHEN l.Net <= 0 OR w.PostedMicros <= 0 THEN 0 "
                    + "WHEN l.Net > w.PostedMicros THEN w.PostedMicros ELSE l.Net END "
                    + "FROM Wallets w JOIN (SELECT TenantId, SUM(DeltaPostedMicros) AS Net FROM LedgerEntries "
                    + "WHERE Movement IN (''Reward'', ''RewardReversal'', ''Consume'') GROUP BY TenantId) l "
                    + "ON l.TenantId = w.TenantId WHERE w.Currency = ''USD''')"
            );

            migrationBuilder.AddCheckConstraint(
                name: "CK_Wallets_Balances",
                table: "Wallets",
                sql: "([PostedMicros] >= [HeldMicros] OR [Status] = 'Frozen') AND [HeldMicros] >= 0"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(name: "CK_Wallets_Balances", table: "Wallets");

            migrationBuilder.DropColumn(name: "FrozenForNegativeBalance", table: "Wallets");

            migrationBuilder.DropColumn(name: "RewardMicros", table: "Wallets");

            migrationBuilder.DropColumn(name: "DisputeVersion", table: "FundingCredits");

            migrationBuilder.DropColumn(name: "DisputedMicros", table: "FundingCredits");

            migrationBuilder.DropColumn(name: "RefundedMicros", table: "FundingCredits");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Wallets_Balances",
                table: "Wallets",
                sql: "[PostedMicros] >= [HeldMicros] AND [HeldMicros] >= 0"
            );
        }
    }
}
