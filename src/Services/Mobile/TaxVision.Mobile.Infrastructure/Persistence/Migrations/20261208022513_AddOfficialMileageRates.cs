using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Mobile.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOfficialMileageRates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MobileStandardMileageRates_Purpose_EffectiveFrom",
                table: "MobileStandardMileageRates"
            );

            migrationBuilder.DropIndex(
                name: "IX_MobileMileageRates_TenantId_Purpose_EffectiveFrom",
                table: "MobileMileageRates"
            );

            migrationBuilder.AddColumn<decimal>(
                name: "DeductionAmount",
                table: "MobileTrips",
                type: "decimal(19,2)",
                precision: 19,
                scale: 2,
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "DeductionCalculatedAtUtc",
                table: "MobileTrips",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "DeductionRateId",
                table: "MobileTrips",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<decimal>(
                name: "DeductionRatePerMile",
                table: "MobileTrips",
                type: "decimal(10,4)",
                precision: 10,
                scale: 4,
                nullable: true
            );

            migrationBuilder.AlterColumn<string>(
                name: "Source",
                table: "MobileStandardMileageRates",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(64)",
                oldMaxLength: 64
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "ClosedAtUtc",
                table: "MobileStandardMileageRates",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "ClosedBy",
                table: "MobileStandardMileageRates",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "ClosedReason",
                table: "MobileStandardMileageRates",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "CreatedAtUtc",
                table: "MobileStandardMileageRates",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified)
            );

            migrationBuilder.AddColumn<Guid>(
                name: "CreatedBy",
                table: "MobileStandardMileageRates",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "Reason",
                table: "MobileStandardMileageRates",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "SourceUrl",
                table: "MobileStandardMileageRates",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "MobileStandardMileageRates",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: ""
            );

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "MobileStandardMileageRates",
                type: "int",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<Guid>(
                name: "CreatedBy",
                table: "MobileMileageRates",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "RemovedAtUtc",
                table: "MobileMileageRates",
                type: "datetime2",
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "RemovedBy",
                table: "MobileMileageRates",
                type: "uniqueidentifier",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "MobileMileagePolicies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MinimumRetentionYears = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MobileMileagePolicies", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "MobileTripDeductionChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TripId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Cause = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    PurposeBefore = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    PurposeAfter = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    RateBefore = table.Column<decimal>(type: "decimal(10,4)", precision: 10, scale: 4, nullable: true),
                    RateAfter = table.Column<decimal>(type: "decimal(10,4)", precision: 10, scale: 4, nullable: true),
                    AmountBefore = table.Column<decimal>(
                        type: "decimal(19,2)",
                        precision: 19,
                        scale: 2,
                        nullable: true
                    ),
                    AmountAfter = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ChangedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MobileTripDeductionChanges", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "MobileMileagePolicyChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    YearsBefore = table.Column<int>(type: "int", nullable: false),
                    YearsAfter = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ChangedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MobileMileagePolicyChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MobileMileagePolicyChanges_MobileMileagePolicies_PolicyId",
                        column: x => x.PolicyId,
                        principalTable: "MobileMileagePolicies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("0384a26b-a345-09de-6960-5492d59934a9"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("13d78ee2-2f3d-93dc-ad14-c2a1477cd06a"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("145b5c45-2fd8-71c4-a240-2158e24072ab"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "Source",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "IRS Announcement 2026-11",
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("17e78014-5c0b-e475-2515-16795f77244b"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("28d06d6d-ce92-04d6-b873-90eb8c609e45"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "Source",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "IRS Announcement 2026-11",
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("37b9e110-65f5-411e-a8e1-92da1b236e82"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("407ef66c-e907-b246-5161-03111869a28d"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "Source",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "IRS Announcement 2026-11",
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("4aa2b5d6-93b5-d0a1-18cf-4ffcbac3c4e8"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("4e0e4bfc-c3e9-0941-10eb-a0fc0b90f487"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("4f047b57-d29a-4e22-e6b7-42526e2493e1"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("5acf69f4-b0fd-07d5-76f7-e33eb971d46c"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "Source",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "IRS Announcement 2026-11",
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("5f3c5738-0f73-f3dc-657d-9245d5d670ed"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("67d9abc7-2252-5e25-c12e-0a78b7043342"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("68b0d5e9-adca-e006-0fb6-9639379429e8"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("69b6fc4f-8d7b-a81f-2a49-41998a4b1b10"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("717dd18a-a601-fcdf-e678-8c09616395fa"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("73bb53d7-9a6f-6228-9896-368e21ef767c"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("7bc8041e-a2f1-48f9-7ac2-9b5d33966959"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("7c4c5da8-f433-33e8-c0e3-5f7a67006ac8"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "Source",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "IRS Notice 2026-10",
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("805557c0-7a85-bc3a-0743-1d5ec4b69656"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "Source",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "IRS Notice 2026-10",
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("92c04825-dce4-e370-5138-7df8e5d81f85"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("978fe4e5-74a0-c81b-68ee-aec68308d811"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("98e8b6eb-bdab-b696-e9d7-fe37fa9b351e"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("a0b8c5d3-a8f4-82c1-c866-4a4324fc6036"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("a1bf252f-ab6c-ce5a-eca6-98b6db4b6dee"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("ac928479-d380-4282-1f3e-f77b66e7eab7"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("ad7bf7e5-a631-1a7a-ae6c-3fb5d161369a"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("b94a1b28-e6e6-2daf-954d-28d87253912b"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("c55c6c5f-8533-017a-cbc9-53d309ffdca9"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("d73dbd30-35c8-39c9-eb9e-6b59ad0ab7b5"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "Source",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "IRS Notice 2026-10",
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("dd25efbe-dc19-f3f1-28bd-8fce8f92f2e3"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("de4f7b45-234e-ffe1-04b1-cc7f8e3e9e49"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("de584ec6-db4a-d2ce-49a1-afbd5252a9bf"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("df36630c-24d8-df03-7fa4-25a9b218c996"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "Source",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "IRS Notice 2026-10",
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("dfdcb798-446c-213a-bb8b-31716fcdc5dd"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("ec561439-0614-b309-8148-3c48d474b623"),
                columns: new[]
                {
                    "ClosedAtUtc",
                    "ClosedBy",
                    "ClosedReason",
                    "CreatedAtUtc",
                    "CreatedBy",
                    "Reason",
                    "SourceUrl",
                    "Status",
                    "Version",
                },
                values: new object[]
                {
                    null,
                    null,
                    null,
                    new DateTime(2026, 11, 25, 0, 0, 0, 0, DateTimeKind.Utc),
                    null,
                    null,
                    "https://www.irs.gov/tax-professionals/standard-mileage-rates",
                    "Published",
                    1,
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_MobileTrips_DeductionRateId",
                table: "MobileTrips",
                column: "DeductionRateId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_MobileStandardMileageRates_Purpose_EffectiveFrom_Version",
                table: "MobileStandardMileageRates",
                columns: new[] { "Purpose", "EffectiveFrom", "Version" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "UX_MobileStandardMileageRates_Published",
                table: "MobileStandardMileageRates",
                columns: new[] { "Purpose", "EffectiveFrom" },
                unique: true,
                filter: "[Status] = 'Published'"
            );

            migrationBuilder.CreateIndex(
                name: "IX_MobileMileageRates_TenantId_Purpose_EffectiveFrom",
                table: "MobileMileageRates",
                columns: new[] { "TenantId", "Purpose", "EffectiveFrom" },
                unique: true,
                filter: "[RemovedAtUtc] IS NULL"
            );

            migrationBuilder.CreateIndex(
                name: "IX_MobileMileagePolicyChanges_AtUtc",
                table: "MobileMileagePolicyChanges",
                column: "AtUtc"
            );

            migrationBuilder.CreateIndex(
                name: "IX_MobileMileagePolicyChanges_PolicyId",
                table: "MobileMileagePolicyChanges",
                column: "PolicyId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_MobileTripDeductionChanges_TenantId_TripId_AtUtc",
                table: "MobileTripDeductionChanges",
                columns: new[] { "TenantId", "TripId", "AtUtc" }
            );

            migrationBuilder.AddForeignKey(
                name: "FK_MobileTrips_MobileStandardMileageRates_DeductionRateId",
                table: "MobileTrips",
                column: "DeductionRateId",
                principalTable: "MobileStandardMileageRates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MobileTrips_MobileStandardMileageRates_DeductionRateId",
                table: "MobileTrips"
            );

            migrationBuilder.DropTable(name: "MobileMileagePolicyChanges");

            migrationBuilder.DropTable(name: "MobileTripDeductionChanges");

            migrationBuilder.DropTable(name: "MobileMileagePolicies");

            migrationBuilder.DropIndex(name: "IX_MobileTrips_DeductionRateId", table: "MobileTrips");

            migrationBuilder.DropIndex(
                name: "IX_MobileStandardMileageRates_Purpose_EffectiveFrom_Version",
                table: "MobileStandardMileageRates"
            );

            migrationBuilder.DropIndex(
                name: "UX_MobileStandardMileageRates_Published",
                table: "MobileStandardMileageRates"
            );

            migrationBuilder.DropIndex(
                name: "IX_MobileMileageRates_TenantId_Purpose_EffectiveFrom",
                table: "MobileMileageRates"
            );

            migrationBuilder.DropColumn(name: "DeductionAmount", table: "MobileTrips");

            migrationBuilder.DropColumn(name: "DeductionCalculatedAtUtc", table: "MobileTrips");

            migrationBuilder.DropColumn(name: "DeductionRateId", table: "MobileTrips");

            migrationBuilder.DropColumn(name: "DeductionRatePerMile", table: "MobileTrips");

            migrationBuilder.DropColumn(name: "ClosedAtUtc", table: "MobileStandardMileageRates");

            migrationBuilder.DropColumn(name: "ClosedBy", table: "MobileStandardMileageRates");

            migrationBuilder.DropColumn(name: "ClosedReason", table: "MobileStandardMileageRates");

            migrationBuilder.DropColumn(name: "CreatedAtUtc", table: "MobileStandardMileageRates");

            migrationBuilder.DropColumn(name: "CreatedBy", table: "MobileStandardMileageRates");

            migrationBuilder.DropColumn(name: "Reason", table: "MobileStandardMileageRates");

            migrationBuilder.DropColumn(name: "SourceUrl", table: "MobileStandardMileageRates");

            migrationBuilder.DropColumn(name: "Status", table: "MobileStandardMileageRates");

            migrationBuilder.DropColumn(name: "Version", table: "MobileStandardMileageRates");

            migrationBuilder.DropColumn(name: "CreatedBy", table: "MobileMileageRates");

            migrationBuilder.DropColumn(name: "RemovedAtUtc", table: "MobileMileageRates");

            migrationBuilder.DropColumn(name: "RemovedBy", table: "MobileMileageRates");

            migrationBuilder.AlterColumn<string>(
                name: "Source",
                table: "MobileStandardMileageRates",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(128)",
                oldMaxLength: 128
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("145b5c45-2fd8-71c4-a240-2158e24072ab"),
                column: "Source",
                value: "IRS standard mileage rates"
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("28d06d6d-ce92-04d6-b873-90eb8c609e45"),
                column: "Source",
                value: "IRS standard mileage rates"
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("407ef66c-e907-b246-5161-03111869a28d"),
                column: "Source",
                value: "IRS standard mileage rates"
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("5acf69f4-b0fd-07d5-76f7-e33eb971d46c"),
                column: "Source",
                value: "IRS standard mileage rates"
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("7c4c5da8-f433-33e8-c0e3-5f7a67006ac8"),
                column: "Source",
                value: "IRS standard mileage rates"
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("805557c0-7a85-bc3a-0743-1d5ec4b69656"),
                column: "Source",
                value: "IRS standard mileage rates"
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("d73dbd30-35c8-39c9-eb9e-6b59ad0ab7b5"),
                column: "Source",
                value: "IRS standard mileage rates"
            );

            migrationBuilder.UpdateData(
                table: "MobileStandardMileageRates",
                keyColumn: "Id",
                keyValue: new Guid("df36630c-24d8-df03-7fa4-25a9b218c996"),
                column: "Source",
                value: "IRS standard mileage rates"
            );

            migrationBuilder.CreateIndex(
                name: "IX_MobileStandardMileageRates_Purpose_EffectiveFrom",
                table: "MobileStandardMileageRates",
                columns: new[] { "Purpose", "EffectiveFrom" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_MobileMileageRates_TenantId_Purpose_EffectiveFrom",
                table: "MobileMileageRates",
                columns: new[] { "TenantId", "Purpose", "EffectiveFrom" },
                unique: true
            );
        }
    }
}
