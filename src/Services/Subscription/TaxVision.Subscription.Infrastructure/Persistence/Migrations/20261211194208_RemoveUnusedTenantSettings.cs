using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Subscription.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveUnusedTenantSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "AllowAutoRenewSeats", table: "SubscriptionTenantSettings");

            migrationBuilder.DropColumn(name: "AllowAutoRenewTenantSubscription", table: "SubscriptionTenantSettings");

            migrationBuilder.DropColumn(name: "AllowTrial", table: "SubscriptionTenantSettings");

            migrationBuilder.DropColumn(name: "AutoRenewCascadeMode", table: "SubscriptionTenantSettings");

            migrationBuilder.DropColumn(name: "DefaultSeatRenewalDays", table: "SubscriptionTenantSettings");

            migrationBuilder.DropColumn(name: "MinSeatsRequired", table: "SubscriptionTenantSettings");

            migrationBuilder.DropColumn(name: "NotifyAfterFailedRenewalDays", table: "SubscriptionTenantSettings");

            migrationBuilder.DropColumn(name: "NotifyBeforeRenewalDays", table: "SubscriptionTenantSettings");

            migrationBuilder.DropColumn(
                name: "SuspendTenantWhenBaseSubscriptionExpired",
                table: "SubscriptionTenantSettings"
            );

            migrationBuilder.DropColumn(name: "SuspendUserWhenSeatExpired", table: "SubscriptionTenantSettings");

            migrationBuilder.DropColumn(name: "TrialDays", table: "SubscriptionTenantSettings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AllowAutoRenewSeats",
                table: "SubscriptionTenantSettings",
                type: "bit",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddColumn<bool>(
                name: "AllowAutoRenewTenantSubscription",
                table: "SubscriptionTenantSettings",
                type: "bit",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddColumn<bool>(
                name: "AllowTrial",
                table: "SubscriptionTenantSettings",
                type: "bit",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddColumn<string>(
                name: "AutoRenewCascadeMode",
                table: "SubscriptionTenantSettings",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: ""
            );

            migrationBuilder.AddColumn<int>(
                name: "DefaultSeatRenewalDays",
                table: "SubscriptionTenantSettings",
                type: "int",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<int>(
                name: "MinSeatsRequired",
                table: "SubscriptionTenantSettings",
                type: "int",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<int>(
                name: "NotifyAfterFailedRenewalDays",
                table: "SubscriptionTenantSettings",
                type: "int",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<string>(
                name: "NotifyBeforeRenewalDays",
                table: "SubscriptionTenantSettings",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: ""
            );

            migrationBuilder.AddColumn<bool>(
                name: "SuspendTenantWhenBaseSubscriptionExpired",
                table: "SubscriptionTenantSettings",
                type: "bit",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddColumn<bool>(
                name: "SuspendUserWhenSeatExpired",
                table: "SubscriptionTenantSettings",
                type: "bit",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddColumn<int>(
                name: "TrialDays",
                table: "SubscriptionTenantSettings",
                type: "int",
                nullable: false,
                defaultValue: 0
            );
        }
    }
}
