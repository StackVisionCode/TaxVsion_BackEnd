using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Auth.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlatformAuthorizationPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlatformAuthorizationPolicies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GlobalMode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ServiceModesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    ChangedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformAuthorizationPolicies", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "PlatformAuthorizationPolicyChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    Before = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    After = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ChangedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformAuthorizationPolicyChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PlatformAuthorizationPolicyChanges_PlatformAuthorizationPolicies_PolicyId",
                        column: x => x.PolicyId,
                        principalTable: "PlatformAuthorizationPolicies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAuthorizationPolicyChanges_AtUtc",
                table: "PlatformAuthorizationPolicyChanges",
                column: "AtUtc"
            );

            migrationBuilder.CreateIndex(
                name: "IX_PlatformAuthorizationPolicyChanges_PolicyId",
                table: "PlatformAuthorizationPolicyChanges",
                column: "PolicyId"
            );

            // Fila inicial: Legacy en todo, versión 1 (comportamiento de hoy).
            migrationBuilder.Sql(
                """
                IF NOT EXISTS (SELECT 1 FROM [PlatformAuthorizationPolicies] WHERE [Id] = '0c6a5e2f-7b31-4d8e-a9f4-00000000a11d')
                    INSERT INTO [PlatformAuthorizationPolicies]
                        ([Id], [GlobalMode], [ServiceModesJson], [Version], [ChangedByUserId], [Reason], [ChangedAtUtc])
                    VALUES
                        ('0c6a5e2f-7b31-4d8e-a9f4-00000000a11d', N'Legacy', N'{}', 1,
                         '00000000-0000-0000-0000-000000000000', N'Initial mode', SYSUTCDATETIME());
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "PlatformAuthorizationPolicyChanges");

            migrationBuilder.DropTable(name: "PlatformAuthorizationPolicies");
        }
    }
}
