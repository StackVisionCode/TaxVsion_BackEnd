using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Subscription.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPriceEditionsAndPriceMigrations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ContractedMonthlyAmount",
                table: "TenantAddOns",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true
            );

            migrationBuilder.AddColumn<decimal>(
                name: "ContractedYearlyAmount",
                table: "TenantAddOns",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "PriceEditionId",
                table: "TenantAddOns",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<decimal>(
                name: "ScheduledMonthlyAmount",
                table: "TenantAddOns",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ScheduledPriceAtUtc",
                table: "TenantAddOns",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "ScheduledPriceEditionId",
                table: "TenantAddOns",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "ScheduledPriceMigrationId",
                table: "TenantAddOns",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<decimal>(
                name: "ScheduledYearlyAmount",
                table: "TenantAddOns",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true
            );

            migrationBuilder.AddColumn<decimal>(
                name: "ContractedMonthlyAmount",
                table: "SubscriptionSeats",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true
            );

            migrationBuilder.AddColumn<decimal>(
                name: "ContractedYearlyAmount",
                table: "SubscriptionSeats",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "PriceEditionId",
                table: "SubscriptionSeats",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<decimal>(
                name: "ScheduledMonthlyAmount",
                table: "SubscriptionSeats",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ScheduledPriceAtUtc",
                table: "SubscriptionSeats",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "ScheduledPriceEditionId",
                table: "SubscriptionSeats",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "ScheduledPriceMigrationId",
                table: "SubscriptionSeats",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<decimal>(
                name: "ScheduledYearlyAmount",
                table: "SubscriptionSeats",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "PriceEditionId",
                table: "SeatPriceTiers",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "PriceVersion",
                table: "SeatPriceTiers",
                type: "int",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<Guid>(
                name: "CurrentPriceEditionId",
                table: "AddOnDefinitions",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "PriceVersion",
                table: "AddOnDefinitions",
                type: "int",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.CreateTable(
                name: "AddOnPriceEditions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AddOnDefinitionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    EffectiveFromUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AddOnPriceEditions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AddOnPriceEditions_AddOnDefinitions_AddOnDefinitionId",
                        column: x => x.AddOnDefinitionId,
                        principalTable: "AddOnDefinitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "PriceMigrations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConceptKind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ConceptId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConceptCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    ConceptName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ToEditionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ToEditionVersion = table.Column<int>(type: "int", nullable: false),
                    NoticeDays = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    RequestedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CancelledAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CancelReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceMigrations", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "SeatPriceEditions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SeatPricingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SeatType = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    MonthlyAmount = table.Column<decimal>(
                        type: "decimal(18,4)",
                        precision: 18,
                        scale: 4,
                        nullable: false
                    ),
                    MonthlyCurrency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    YearlyAmount = table.Column<decimal>(
                        type: "decimal(18,4)",
                        precision: 18,
                        scale: 4,
                        nullable: false
                    ),
                    YearlyCurrency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                    EffectiveFromUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeatPriceEditions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SeatPriceEditions_SeatPricings_SeatPricingId",
                        column: x => x.SeatPricingId,
                        principalTable: "SeatPricings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "AddOnPriceEditionTiers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AddOnPriceEditionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BillingCycle = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    MinQuantity = table.Column<int>(type: "int", nullable: false),
                    MaxQuantity = table.Column<int>(type: "int", nullable: true),
                    UnitAmount = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AddOnPriceEditionTiers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AddOnPriceEditionTiers_AddOnPriceEditions_AddOnPriceEditionId",
                        column: x => x.AddOnPriceEditionId,
                        principalTable: "AddOnPriceEditions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "PriceMigrationOffices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PriceMigrationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Outcome = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Detail = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    EffectiveAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ProcessedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceMigrationOffices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PriceMigrationOffices_PriceMigrations_PriceMigrationId",
                        column: x => x.PriceMigrationId,
                        principalTable: "PriceMigrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_AddOnPriceEditions_AddOnDefinitionId_Version",
                table: "AddOnPriceEditions",
                columns: new[] { "AddOnDefinitionId", "Version" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_AddOnPriceEditionTiers_AddOnPriceEditionId",
                table: "AddOnPriceEditionTiers",
                column: "AddOnPriceEditionId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_PriceMigrationOffices_PriceMigrationId_TenantId",
                table: "PriceMigrationOffices",
                columns: new[] { "PriceMigrationId", "TenantId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_PriceMigrations_Status_CreatedAtUtc",
                table: "PriceMigrations",
                columns: new[] { "Status", "CreatedAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SeatPriceEditions_SeatPricingId_SeatType_Version",
                table: "SeatPriceEditions",
                columns: new[] { "SeatPricingId", "SeatType", "Version" },
                unique: true
            );

            // Relleno (PRC-01/PRC-02): la edición 1 de cada add-on y tipo de asiento es el precio del catálogo en el
            // momento de esta migración. Cada compra viva guarda esa edición y sus dos precios: el del ciclo que paga
            // es su precio actual (lo pagado no cambia) y el del otro ciclo es el vigente del catálogo hoy. Desde aquí
            // quedan congelados; solo una migración de precio los cambia. Solo escribe columnas y tablas nuevas.
            migrationBuilder.Sql(
                """
                INSERT INTO [AddOnPriceEditions] ([Id], [AddOnDefinitionId], [Version], [EffectiveFromUtc], [Reason], [CreatedBy])
                SELECT NEWID(), d.[Id], 1, SYSUTCDATETIME(), N'Initial price (backfill)', '00000000-0000-0000-0000-000000000000'
                FROM [AddOnDefinitions] d
                WHERE EXISTS (SELECT 1 FROM [AddOnPriceTiers] t WHERE t.[AddOnDefinitionId] = d.[Id])
                  AND NOT EXISTS (SELECT 1 FROM [AddOnPriceEditions] e WHERE e.[AddOnDefinitionId] = d.[Id]);
                """
            );
            migrationBuilder.Sql(
                """
                INSERT INTO [AddOnPriceEditionTiers] ([Id], [AddOnPriceEditionId], [BillingCycle], [MinQuantity], [MaxQuantity], [UnitAmount], [Currency])
                SELECT NEWID(), e.[Id], t.[BillingCycle], t.[MinQuantity], t.[MaxQuantity], t.[UnitAmount], t.[Currency]
                FROM [AddOnPriceTiers] t
                JOIN [AddOnPriceEditions] e ON e.[AddOnDefinitionId] = t.[AddOnDefinitionId] AND e.[Version] = 1;
                """
            );
            migrationBuilder.Sql(
                """
                UPDATE d SET d.[CurrentPriceEditionId] = e.[Id], d.[PriceVersion] = 1
                FROM [AddOnDefinitions] d
                JOIN [AddOnPriceEditions] e ON e.[AddOnDefinitionId] = d.[Id] AND e.[Version] = 1
                WHERE d.[PriceVersion] = 0;
                """
            );
            migrationBuilder.Sql(
                """
                INSERT INTO [SeatPriceEditions] ([Id], [SeatPricingId], [SeatType], [Version], [MonthlyAmount], [MonthlyCurrency], [YearlyAmount], [YearlyCurrency], [EffectiveFromUtc], [Reason], [CreatedBy])
                SELECT NEWID(), m.[SeatPricingId], m.[SeatType], 1, m.[UnitAmount], m.[Currency], y.[UnitAmount], y.[Currency], SYSUTCDATETIME(), N'Initial price (backfill)', '00000000-0000-0000-0000-000000000000'
                FROM [SeatPriceTiers] m
                JOIN [SeatPriceTiers] y ON y.[SeatPricingId] = m.[SeatPricingId] AND y.[SeatType] = m.[SeatType] AND y.[BillingCycle] = 'Yearly'
                WHERE m.[BillingCycle] = 'Monthly'
                  AND NOT EXISTS (SELECT 1 FROM [SeatPriceEditions] e WHERE e.[SeatPricingId] = m.[SeatPricingId] AND e.[SeatType] = m.[SeatType]);
                """
            );
            migrationBuilder.Sql(
                """
                UPDATE t SET t.[PriceEditionId] = e.[Id], t.[PriceVersion] = 1
                FROM [SeatPriceTiers] t
                JOIN [SeatPriceEditions] e ON e.[SeatPricingId] = t.[SeatPricingId] AND e.[SeatType] = t.[SeatType] AND e.[Version] = 1
                WHERE t.[PriceVersion] = 0;
                """
            );
            migrationBuilder.Sql(
                """
                UPDATE a SET
                    a.[PriceEditionId] = d.[CurrentPriceEditionId],
                    a.[ContractedMonthlyAmount] = CASE WHEN a.[BillingCycle] = 'Monthly' THEN a.[UnitPriceAmount] ELSE
                        (SELECT TOP 1 t.[UnitAmount] FROM [AddOnPriceTiers] t
                         WHERE t.[AddOnDefinitionId] = a.[AddOnDefinitionId] AND t.[BillingCycle] = 'Monthly'
                           AND a.[Quantity] >= t.[MinQuantity] AND (t.[MaxQuantity] IS NULL OR a.[Quantity] <= t.[MaxQuantity])
                         ORDER BY t.[MinQuantity]) END,
                    a.[ContractedYearlyAmount] = CASE WHEN a.[BillingCycle] = 'Yearly' THEN a.[UnitPriceAmount] ELSE
                        (SELECT TOP 1 t.[UnitAmount] FROM [AddOnPriceTiers] t
                         WHERE t.[AddOnDefinitionId] = a.[AddOnDefinitionId] AND t.[BillingCycle] = 'Yearly'
                           AND a.[Quantity] >= t.[MinQuantity] AND (t.[MaxQuantity] IS NULL OR a.[Quantity] <= t.[MaxQuantity])
                         ORDER BY t.[MinQuantity]) END
                FROM [TenantAddOns] a
                JOIN [AddOnDefinitions] d ON d.[Id] = a.[AddOnDefinitionId]
                WHERE a.[ContractedMonthlyAmount] IS NULL AND a.[ContractedYearlyAmount] IS NULL;
                """
            );
            migrationBuilder.Sql(
                """
                UPDATE s SET
                    s.[PriceEditionId] = COALESCE(m.[PriceEditionId], y.[PriceEditionId]),
                    s.[ContractedMonthlyAmount] = CASE WHEN s.[BillingCycle] = 'Monthly' THEN s.[UnitPriceAmount] ELSE m.[UnitAmount] END,
                    s.[ContractedYearlyAmount] = CASE WHEN s.[BillingCycle] = 'Yearly' THEN s.[UnitPriceAmount] ELSE y.[UnitAmount] END
                FROM [SubscriptionSeats] s
                LEFT JOIN [SeatPriceTiers] m ON m.[SeatType] = s.[Type] AND m.[BillingCycle] = 'Monthly'
                LEFT JOIN [SeatPriceTiers] y ON y.[SeatType] = s.[Type] AND y.[BillingCycle] = 'Yearly'
                WHERE s.[ContractedMonthlyAmount] IS NULL AND s.[ContractedYearlyAmount] IS NULL;
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "AddOnPriceEditionTiers");

            migrationBuilder.DropTable(name: "PriceMigrationOffices");

            migrationBuilder.DropTable(name: "SeatPriceEditions");

            migrationBuilder.DropTable(name: "AddOnPriceEditions");

            migrationBuilder.DropTable(name: "PriceMigrations");

            migrationBuilder.DropColumn(name: "ContractedMonthlyAmount", table: "TenantAddOns");

            migrationBuilder.DropColumn(name: "ContractedYearlyAmount", table: "TenantAddOns");

            migrationBuilder.DropColumn(name: "PriceEditionId", table: "TenantAddOns");

            migrationBuilder.DropColumn(name: "ScheduledMonthlyAmount", table: "TenantAddOns");

            migrationBuilder.DropColumn(name: "ScheduledPriceAtUtc", table: "TenantAddOns");

            migrationBuilder.DropColumn(name: "ScheduledPriceEditionId", table: "TenantAddOns");

            migrationBuilder.DropColumn(name: "ScheduledPriceMigrationId", table: "TenantAddOns");

            migrationBuilder.DropColumn(name: "ScheduledYearlyAmount", table: "TenantAddOns");

            migrationBuilder.DropColumn(name: "ContractedMonthlyAmount", table: "SubscriptionSeats");

            migrationBuilder.DropColumn(name: "ContractedYearlyAmount", table: "SubscriptionSeats");

            migrationBuilder.DropColumn(name: "PriceEditionId", table: "SubscriptionSeats");

            migrationBuilder.DropColumn(name: "ScheduledMonthlyAmount", table: "SubscriptionSeats");

            migrationBuilder.DropColumn(name: "ScheduledPriceAtUtc", table: "SubscriptionSeats");

            migrationBuilder.DropColumn(name: "ScheduledPriceEditionId", table: "SubscriptionSeats");

            migrationBuilder.DropColumn(name: "ScheduledPriceMigrationId", table: "SubscriptionSeats");

            migrationBuilder.DropColumn(name: "ScheduledYearlyAmount", table: "SubscriptionSeats");

            migrationBuilder.DropColumn(name: "PriceEditionId", table: "SeatPriceTiers");

            migrationBuilder.DropColumn(name: "PriceVersion", table: "SeatPriceTiers");

            migrationBuilder.DropColumn(name: "CurrentPriceEditionId", table: "AddOnDefinitions");

            migrationBuilder.DropColumn(name: "PriceVersion", table: "AddOnDefinitions");
        }
    }
}
