using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddInvestmentOfferingParty : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OfferingAgencyId",
                table: "InvestmentProjects",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OwnershipVerificationNote",
                table: "InvestmentProjects",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "OwnershipVerifiedAt",
                table: "InvestmentProjects",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OwnershipVerifiedByUserId",
                table: "InvestmentProjects",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvestmentProjects_OfferingAgencyId",
                table: "InvestmentProjects",
                column: "OfferingAgencyId");

            migrationBuilder.AddForeignKey(
                name: "FK_InvestmentProjects_Agencies_OfferingAgencyId",
                table: "InvestmentProjects",
                column: "OfferingAgencyId",
                principalTable: "Agencies",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_InvestmentProjects_Agencies_OfferingAgencyId",
                table: "InvestmentProjects");

            migrationBuilder.DropIndex(
                name: "IX_InvestmentProjects_OfferingAgencyId",
                table: "InvestmentProjects");

            migrationBuilder.DropColumn(
                name: "OfferingAgencyId",
                table: "InvestmentProjects");

            migrationBuilder.DropColumn(
                name: "OwnershipVerificationNote",
                table: "InvestmentProjects");

            migrationBuilder.DropColumn(
                name: "OwnershipVerifiedAt",
                table: "InvestmentProjects");

            migrationBuilder.DropColumn(
                name: "OwnershipVerifiedByUserId",
                table: "InvestmentProjects");
        }
    }
}
