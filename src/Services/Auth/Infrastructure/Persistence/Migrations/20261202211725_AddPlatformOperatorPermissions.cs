using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlatformOperatorPermissions : Migration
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
                        new Guid("0fbb475a-7f8c-47c6-8254-8fe3abf25fb4"),
                        "PlatformAdmin",
                        "platform.settings.domain.manage",
                        "Change the platform domain and API host",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("178003a4-187d-4a98-8f8e-8e3a3cb74cf8"),
                        "PlatformAdmin",
                        "platform.subscriptions.extensions.manage",
                        "Extend an office's paid period",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("1d714b41-92bd-42cc-b841-9c35b4d6c2b7"),
                        "PlatformAdmin",
                        "platform.tenants.status.manage",
                        "Suspend or reactivate an office",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("1db163b0-5071-49dd-b9da-d7930bacb22c"),
                        "PlatformAdmin",
                        "platform.security.access_review.manage",
                        "Run the quarterly operator access review",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("1ecf2f65-7d21-432c-8e63-bdd32d8a1783"),
                        "PlatformAdmin",
                        "platform.roles.read",
                        "Read platform roles",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("2e3e153a-de8d-4e69-a5b0-1fcea82244d1"),
                        "PlatformAdmin",
                        "platform.audit.export",
                        "Export the operator audit log",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("2fe6e690-e417-4d91-98cd-8ce323b63c30"),
                        "PlatformAdmin",
                        "platform.subscriptions.discounts.manage",
                        "Manage an office's discount (Sales with a cap)",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("31505a5c-6e5e-47b5-89a2-229e7bd95926"),
                        "PlatformAdmin",
                        "platform.metrics.commercial.read",
                        "Read commercial metrics (MRR, churn)",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("33083fb7-d9d6-47df-949a-7d93d07a6097"),
                        "PlatformAdmin",
                        "platform.templates.manage",
                        "Manage system email templates and layouts",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("3b9cd8e7-d868-46e2-a992-9633dd28e219"),
                        "PlatformAdmin",
                        "platform.security.events.read",
                        "Read security events across offices",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("3cf37a22-736e-49a1-b090-70dab4697936"),
                        "PlatformAdmin",
                        "platform.tenants.branding.manage",
                        "Manage an office's brand on its behalf",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("40dc9505-f03a-481a-94ba-2f1be4ca8e17"),
                        "PlatformAdmin",
                        "platform.support.supervise",
                        "Supervise the support inbox",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("47a6a218-f327-4c7f-903a-ac6c61f927a9"),
                        "PlatformAdmin",
                        "platform.system.health.read",
                        "Read system health, jobs and messaging",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("53ff23e4-1a52-4cf3-950f-775031e0ba09"),
                        "PlatformAdmin",
                        "platform.tenants.create",
                        "Create an office directly",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("5635c397-b442-4e91-922f-176ff00a8a19"),
                        "PlatformAdmin",
                        "platform.subscriptions.read",
                        "Read an office's subscription",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("5736b6c1-9f34-4fcd-a669-6d1608d5a175"),
                        "PlatformAdmin",
                        "platform.operators.owner.assign",
                        "Grant or remove the Platform Owner role",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("5a923c55-20a1-486b-927d-b94a5353dbc7"),
                        "PlatformAdmin",
                        "platform.billing.revenue.read",
                        "Read collected revenue",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("5aa7355a-4da7-4e2a-bd90-0bbc48243a0f"),
                        "PlatformAdmin",
                        "platform.wallet.adjust",
                        "Adjust an office's Wallet balance",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("5e1b9849-3929-4d8e-949c-af844b1a5516"),
                        "PlatformAdmin",
                        "platform.billing.payment_methods.manage",
                        "Change onboarding payment method availability",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("602c16df-f600-4415-812e-df7b27ebd003"),
                        "PlatformAdmin",
                        "platform.roles.manage",
                        "Create and edit platform roles",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("6711600c-a705-4b9d-8512-60fca83e5d8f"),
                        "PlatformAdmin",
                        "platform.security.sessions.revoke",
                        "Revoke a user's sessions on request",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("6c903f6b-e38b-41e7-ae89-e9f2dd288687"),
                        "PlatformAdmin",
                        "platform.operators.roles.assign",
                        "Assign roles to platform operators",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("6dc1fa44-3206-4cae-a823-102f05d92f4c"),
                        "PlatformAdmin",
                        "platform.tenants.audit.read",
                        "Read an office's domain audit metadata",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("7d804616-8833-4614-90b9-df4c49238180"),
                        "PlatformAdmin",
                        "platform.catalog.read",
                        "Read the plan and add-on catalog",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("83276500-50ad-46ea-8a94-456b713d4e0d"),
                        "PlatformAdmin",
                        "platform.security.incidents.manage",
                        "Record, update and close security incidents and their notices",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("842c747d-f864-4452-baee-d44bc8849f60"),
                        "PlatformAdmin",
                        "platform.content.metadata.read",
                        "Read operational metadata of office content (not the content itself)",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("85bcbf8f-884a-451e-b076-790788a876a4"),
                        "PlatformAdmin",
                        "platform.promotions.activate",
                        "Activate or suspend promotional codes",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("861be350-4153-4b10-bea3-0fd8717b24e3"),
                        "PlatformAdmin",
                        "platform.tenants.close",
                        "Close an office",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("8669cf59-04e1-45d1-836a-780508016766"),
                        "PlatformAdmin",
                        "platform.wallet.read",
                        "Read an office's Wallet",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("8736dc08-1417-4d6f-9522-804a9ed13693"),
                        "PlatformAdmin",
                        "platform.security.authorization_mode.manage",
                        "Change the platform authorization mode",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("87d85b45-52de-4db1-9004-72c1b5dced55"),
                        "PlatformAdmin",
                        "platform.tenants.export",
                        "Export the office directory",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("8ad8d519-5450-4b5b-9679-6591d32234ca"),
                        "PlatformAdmin",
                        "platform.demos.host",
                        "Host demos and see own demos",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("8eb68598-447c-4695-bce8-2fb2e36aabe0"),
                        "PlatformAdmin",
                        "platform.security.attestations.read",
                        "Read operators' confidentiality notice signatures",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("9270fb0b-d886-497a-ba24-cb28a894cea9"),
                        "PlatformAdmin",
                        "platform.subscriptions.manage",
                        "Suspend, reactivate, renew, recalculate or change an office's plan",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("94e5e19e-8b2a-42bb-90fc-df45e1defb12"),
                        "PlatformAdmin",
                        "platform.security.mfa_policy.manage",
                        "Change the operators' MFA method policy",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("97bd8e39-acd5-4021-9338-1f63bf31ca94"),
                        "PlatformAdmin",
                        "platform.tenants.usage.read",
                        "Read an office's usage",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("9fb44146-2d50-4ecb-9a60-766d40d43104"),
                        "PlatformAdmin",
                        "platform.tenants.users.read",
                        "Read an office's staff and invitations (metadata)",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("a5f47c59-34ee-49bb-8d26-1e26b455e4a1"),
                        "PlatformAdmin",
                        "platform.security.attestations.manage",
                        "Draft and publish the confidentiality notice and correct an operator's location",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("ad1215bd-52bf-43fb-afe2-9c02a1dade3b"),
                        "PlatformAdmin",
                        "platform.audit.read",
                        "Read the operator audit log",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("b8cb8842-070c-48d8-b0aa-eecb8cef8130"),
                        "PlatformAdmin",
                        "platform.operators.read",
                        "Read platform operators",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("c57f20cc-727e-490b-8a1d-e4294d4c9bb5"),
                        "PlatformAdmin",
                        "platform.catalog.manage",
                        "Edit catalog drafts, modules and labels",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("c7675d3e-3ce6-497c-bf4a-72896e9031b9"),
                        "PlatformAdmin",
                        "platform.billing.read",
                        "Read platform charges and receipts",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("caae54a2-e28a-4715-8804-ee45d0d6e3b3"),
                        "PlatformAdmin",
                        "platform.payments_client.reprocess",
                        "Reprocess an office's client payment",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("ce1d93b1-8252-40e2-a707-dff63fed9a48"),
                        "PlatformAdmin",
                        "platform.billing.refunds.manage",
                        "Refund platform charges",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("d6eec1fb-5f3d-462d-ac58-c21765271e15"),
                        "PlatformAdmin",
                        "platform.billing.payments.manage",
                        "Cancel or retry platform charges and set legal hold",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("d742d66c-42ab-4ec0-a58a-8cc3639f4635"),
                        "PlatformAdmin",
                        "platform.wallet.freeze",
                        "Freeze or unfreeze an office's Wallet",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("deb15ec6-16e5-4000-b321-36a0fb86d4f7"),
                        "PlatformAdmin",
                        "platform.usage.global.read",
                        "Read usage across all offices",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("e141d4ad-2c08-4f4b-82c8-298b35c73779"),
                        "PlatformAdmin",
                        "platform.security.sessions.read",
                        "Read sessions across offices (masked IP)",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("e4a65cf2-bccf-4830-960e-bba97c743185"),
                        "PlatformAdmin",
                        "platform.subscriptions.overrides.manage",
                        "Manage an office's entitlement exceptions",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("e860322f-fc62-416c-89bb-75e420af07e9"),
                        "PlatformAdmin",
                        "platform.security.emergency.approve",
                        "Approve another operator's emergency access request",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("ebd96531-7cb6-4fa8-9eaa-1f7b341fe655"),
                        "PlatformAdmin",
                        "platform.tenants.users.manage",
                        "Resend or cancel an office's invitations",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("eca78836-88a7-424b-b07e-2334b2f07f87"),
                        "PlatformAdmin",
                        "platform.pricing.publish",
                        "Publish versions and prices that change what is charged",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("ef168842-cb41-42bf-89a8-aa11ae587542"),
                        "PlatformAdmin",
                        "platform.tenants.profile.read",
                        "Read an office's profile (masked)",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("f1e293cc-e369-4256-8f85-b641f2d080a7"),
                        "PlatformAdmin",
                        "platform.security.incidents.read",
                        "Read and export the security incident register (counts only)",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("f295b572-361a-4ec3-b3ec-00d892c46915"),
                        "PlatformAdmin",
                        "platform.tenants.retention.manage",
                        "Manage retention and purge of closed offices",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("f49456e1-4fc0-4b38-8408-f08bbb156634"),
                        "PlatformAdmin",
                        "platform.operators.manage",
                        "Invite, deactivate and reactivate platform operators",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("f970f477-dcb2-4d29-b4d6-ac2bc13e8d12"),
                        "PlatformAdmin",
                        "platform.tenants.read",
                        "Read the office directory",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("fb8d1495-76e4-41bc-a925-64b248e4b43c"),
                        "PlatformAdmin",
                        "platform.security.incident.contain",
                        "Contain a security incident in an office (only through an active emergency grant)",
                        null,
                        false,
                        false,
                        false,
                        false,
                        "platform",
                        true,
                    },
                    {
                        new Guid("ff8fe5ee-1b23-4091-a932-8e74b9ef3284"),
                        "PlatformAdmin",
                        "platform.email.providers.manage",
                        "Manage the system email provider",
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
                keyValue: new Guid("0fbb475a-7f8c-47c6-8254-8fe3abf25fb4")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("178003a4-187d-4a98-8f8e-8e3a3cb74cf8")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("1d714b41-92bd-42cc-b841-9c35b4d6c2b7")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("1db163b0-5071-49dd-b9da-d7930bacb22c")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("1ecf2f65-7d21-432c-8e63-bdd32d8a1783")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("2e3e153a-de8d-4e69-a5b0-1fcea82244d1")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("2fe6e690-e417-4d91-98cd-8ce323b63c30")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("31505a5c-6e5e-47b5-89a2-229e7bd95926")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("33083fb7-d9d6-47df-949a-7d93d07a6097")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("3b9cd8e7-d868-46e2-a992-9633dd28e219")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("3cf37a22-736e-49a1-b090-70dab4697936")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("40dc9505-f03a-481a-94ba-2f1be4ca8e17")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("47a6a218-f327-4c7f-903a-ac6c61f927a9")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("53ff23e4-1a52-4cf3-950f-775031e0ba09")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("5635c397-b442-4e91-922f-176ff00a8a19")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("5736b6c1-9f34-4fcd-a669-6d1608d5a175")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("5a923c55-20a1-486b-927d-b94a5353dbc7")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("5aa7355a-4da7-4e2a-bd90-0bbc48243a0f")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("5e1b9849-3929-4d8e-949c-af844b1a5516")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("602c16df-f600-4415-812e-df7b27ebd003")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("6711600c-a705-4b9d-8512-60fca83e5d8f")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("6c903f6b-e38b-41e7-ae89-e9f2dd288687")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("6dc1fa44-3206-4cae-a823-102f05d92f4c")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("7d804616-8833-4614-90b9-df4c49238180")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("83276500-50ad-46ea-8a94-456b713d4e0d")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("842c747d-f864-4452-baee-d44bc8849f60")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("85bcbf8f-884a-451e-b076-790788a876a4")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("861be350-4153-4b10-bea3-0fd8717b24e3")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("8669cf59-04e1-45d1-836a-780508016766")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("8736dc08-1417-4d6f-9522-804a9ed13693")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("87d85b45-52de-4db1-9004-72c1b5dced55")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("8ad8d519-5450-4b5b-9679-6591d32234ca")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("8eb68598-447c-4695-bce8-2fb2e36aabe0")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("9270fb0b-d886-497a-ba24-cb28a894cea9")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("94e5e19e-8b2a-42bb-90fc-df45e1defb12")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("97bd8e39-acd5-4021-9338-1f63bf31ca94")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("9fb44146-2d50-4ecb-9a60-766d40d43104")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("a5f47c59-34ee-49bb-8d26-1e26b455e4a1")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("ad1215bd-52bf-43fb-afe2-9c02a1dade3b")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("b8cb8842-070c-48d8-b0aa-eecb8cef8130")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("c57f20cc-727e-490b-8a1d-e4294d4c9bb5")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("c7675d3e-3ce6-497c-bf4a-72896e9031b9")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("caae54a2-e28a-4715-8804-ee45d0d6e3b3")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("ce1d93b1-8252-40e2-a707-dff63fed9a48")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("d6eec1fb-5f3d-462d-ac58-c21765271e15")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("d742d66c-42ab-4ec0-a58a-8cc3639f4635")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("deb15ec6-16e5-4000-b321-36a0fb86d4f7")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("e141d4ad-2c08-4f4b-82c8-298b35c73779")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("e4a65cf2-bccf-4830-960e-bba97c743185")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("e860322f-fc62-416c-89bb-75e420af07e9")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("ebd96531-7cb6-4fa8-9eaa-1f7b341fe655")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("eca78836-88a7-424b-b07e-2334b2f07f87")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("ef168842-cb41-42bf-89a8-aa11ae587542")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("f1e293cc-e369-4256-8f85-b641f2d080a7")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("f295b572-361a-4ec3-b3ec-00d892c46915")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("f49456e1-4fc0-4b38-8408-f08bbb156634")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("f970f477-dcb2-4d29-b4d6-ac2bc13e8d12")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("fb8d1495-76e4-41bc-a925-64b248e4b43c")
            );

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("ff8fe5ee-1b23-4091-a932-8e74b9ef3284")
            );
        }
    }
}
