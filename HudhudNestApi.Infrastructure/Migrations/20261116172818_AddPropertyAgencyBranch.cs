using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPropertyAgencyBranch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AgencyBranchId",
                table: "Properties",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Properties_AgencyBranchId",
                table: "Properties",
                column: "AgencyBranchId",
                filter: "\"AgencyBranchId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Properties_AgencyBranches_AgencyBranchId",
                table: "Properties",
                column: "AgencyBranchId",
                principalTable: "AgencyBranches",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Properties_AgencyBranches_AgencyBranchId",
                table: "Properties");

            migrationBuilder.DropIndex(
                name: "IX_Properties_AgencyBranchId",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "AgencyBranchId",
                table: "Properties");
        }
    }
}
