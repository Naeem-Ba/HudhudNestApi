using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAgencyVerificationAndShortStayAgency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AgencyId",
                table: "ShortStayListings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VerificationStatus",
                table: "Agencies",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Unverified");

            migrationBuilder.AddColumn<DateTime>(
                name: "VerifiedAt",
                table: "Agencies",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "VerifiedByUserId",
                table: "Agencies",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AgencyVerificationEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    FromStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ToStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgencyVerificationEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AgencyVerificationEvents_Agencies_AgencyId",
                        column: x => x.AgencyId,
                        principalTable: "Agencies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AgencyVerificationEvents_UserAccounts_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShortStayListings_AgencyId",
                table: "ShortStayListings",
                column: "AgencyId",
                filter: "\"AgencyId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Agencies_VerificationStatus",
                table: "Agencies",
                column: "VerificationStatus");

            migrationBuilder.CreateIndex(
                name: "IX_Agencies_VerifiedByUserId",
                table: "Agencies",
                column: "VerifiedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AgencyVerificationEvents_ActorUserId",
                table: "AgencyVerificationEvents",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AgencyVerificationEvents_AgencyId_CreatedAt",
                table: "AgencyVerificationEvents",
                columns: new[] { "AgencyId", "CreatedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_Agencies_UserAccounts_VerifiedByUserId",
                table: "Agencies",
                column: "VerifiedByUserId",
                principalTable: "UserAccounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ShortStayListings_Agencies_AgencyId",
                table: "ShortStayListings",
                column: "AgencyId",
                principalTable: "Agencies",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Agencies_UserAccounts_VerifiedByUserId",
                table: "Agencies");

            migrationBuilder.DropForeignKey(
                name: "FK_ShortStayListings_Agencies_AgencyId",
                table: "ShortStayListings");

            migrationBuilder.DropTable(
                name: "AgencyVerificationEvents");

            migrationBuilder.DropIndex(
                name: "IX_ShortStayListings_AgencyId",
                table: "ShortStayListings");

            migrationBuilder.DropIndex(
                name: "IX_Agencies_VerificationStatus",
                table: "Agencies");

            migrationBuilder.DropIndex(
                name: "IX_Agencies_VerifiedByUserId",
                table: "Agencies");

            migrationBuilder.DropColumn(
                name: "AgencyId",
                table: "ShortStayListings");

            migrationBuilder.DropColumn(
                name: "VerificationStatus",
                table: "Agencies");

            migrationBuilder.DropColumn(
                name: "VerifiedAt",
                table: "Agencies");

            migrationBuilder.DropColumn(
                name: "VerifiedByUserId",
                table: "Agencies");
        }
    }
}
