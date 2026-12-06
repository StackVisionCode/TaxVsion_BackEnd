using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlatformPolicyAndRepairPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "Permissions",
                columns: new[]
                {
                    "Id",
                    "AllowedActorTypes",
                    "Code",
                    "Description",
                    "GatedModule",
                    "IsAssignableByTenant",
                    "IsCustomerPortal",
                    "IsDangerous",
                    "IsReserved",
                    "Module",
                    "PlatformOnly",
                },
                values: new object[,]
                {
                    {
                        new Guid("09c9c31a-e2f9-4909-b4a3-cc3052800e04"),
                        "PlatformAdmin",
                        "platform.security.session_policy.manage",
                        "Change the platform session policy",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("23eb7164-3ac5-4727-95d2-5341edc5fe85"),
                        "PlatformAdmin",
                        "platform.tenants.channels.manage",
                        "Block or restrict an office's free channels",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("2a438f2a-3172-4442-bbce-14ab261db1d4"),
                        "PlatformAdmin",
                        "platform.quota_policy.manage",
                        "Change platform quota enforcement policies",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("2cc9d354-d76f-4970-b440-6663d3e1ec74"),
                        "PlatformAdmin",
                        "platform.terms.publish",
                        "Publish a new terms version",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("3fcb4b70-f79a-4ffc-a71b-9592244ececa"),
                        "PlatformAdmin",
                        "platform.config.read",
                        "Read platform configuration and policy history",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("4dfc3c3b-18c1-402b-a946-a04e9ff35ab3"),
                        "PlatformAdmin",
                        "platform.wallet.pricing.publish",
                        "Publish the Wallet price list",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("5d5428b3-82da-4138-9b1b-a5b4960e55ce"),
                        "PlatformAdmin",
                        "platform.onboarding.refund",
                        "Cancel an onboarding with refund",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("65304a98-4082-47b0-b802-c47fd7a878c1"),
                        "PlatformAdmin",
                        "platform.operations.repair",
                        "Run maintenance and repair operations",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("89fb1806-dc3f-4287-aa16-2b8dc835698d"),
                        "PlatformAdmin",
                        "platform.demos.manage",
                        "Configure demo booking pages, hosts and schedules",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("9476c36e-9cfc-48d0-b792-5b84ebd65788"),
                        "PlatformAdmin",
                        "platform.onboarding.manage",
                        "Review and resolve onboardings",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("a5ea88f7-f530-4958-8e82-2f9a9b04393e"),
                        "PlatformAdmin",
                        "platform.demos.bookings.read",
                        "Read demo bookings with prospect data",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("d755df98-8d89-40a3-9903-f4cb5455eb3a"),
                        "PlatformAdmin",
                        "platform.demos.bookings.manage",
                        "Cancel, reschedule, reassign and close demo bookings",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("e427f474-114d-4fce-bf3f-3f8cfe53b312"),
                        "PlatformAdmin",
                        "platform.applications.access.manage",
                        "Change the application access policies",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("09c9c31a-e2f9-4909-b4a3-cc3052800e04")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("23eb7164-3ac5-4727-95d2-5341edc5fe85")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("2a438f2a-3172-4442-bbce-14ab261db1d4")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("2cc9d354-d76f-4970-b440-6663d3e1ec74")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("3fcb4b70-f79a-4ffc-a71b-9592244ececa")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("4dfc3c3b-18c1-402b-a946-a04e9ff35ab3")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("5d5428b3-82da-4138-9b1b-a5b4960e55ce")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("65304a98-4082-47b0-b802-c47fd7a878c1")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("89fb1806-dc3f-4287-aa16-2b8dc835698d")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("9476c36e-9cfc-48d0-b792-5b84ebd65788")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("a5ea88f7-f530-4958-8e82-2f9a9b04393e")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("d755df98-8d89-40a3-9903-f4cb5455eb3a")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("e427f474-114d-4fce-bf3f-3f8cfe53b312")
            );
        }
    }
}
