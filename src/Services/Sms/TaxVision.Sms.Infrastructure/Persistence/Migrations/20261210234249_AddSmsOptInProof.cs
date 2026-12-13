using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxVision.Sms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSmsOptInProof : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OptInDisclosure",
                table: "smsOptOuts",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "OptInEvidence",
                table: "smsOptOuts",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "OptedInByUserId",
                table: "smsOptOuts",
                type: "uniqueidentifier",
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "OptInDisclosure", table: "smsOptOuts");

            migrationBuilder.DropColumn(name: "OptInEvidence", table: "smsOptOuts");

            migrationBuilder.DropColumn(name: "OptedInByUserId", table: "smsOptOuts");
        }
    }
}
