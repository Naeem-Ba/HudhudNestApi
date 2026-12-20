using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddShortStayFavoritesAndReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "PropertyId",
                table: "ListingReports",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "ShortStayListingId",
                table: "ListingReports",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ShortStayFavorites",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ShortStayListingId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShortStayFavorites", x => new { x.UserId, x.ShortStayListingId });
                    table.ForeignKey(
                        name: "FK_ShortStayFavorites_ShortStayListings_ShortStayListingId",
                        column: x => x.ShortStayListingId,
                        principalTable: "ShortStayListings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ShortStayFavorites_UserAccounts_UserId",
                        column: x => x.UserId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ListingReports_OpenPerReporterAndShortStay",
                table: "ListingReports",
                columns: new[] { "ReporterUserId", "ShortStayListingId" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"ShortStayListingId\" IS NOT NULL AND \"Status\" IN ('New', 'UnderReview', 'WaitingForInformation', 'ActionRequired')");

            migrationBuilder.CreateIndex(
                name: "IX_ListingReports_ShortStayListingId_CreatedAt",
                table: "ListingReports",
                columns: new[] { "ShortStayListingId", "CreatedAt" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_ListingReports_OneListing",
                table: "ListingReports",
                sql: "(\"PropertyId\" IS NOT NULL AND \"ShortStayListingId\" IS NULL) OR (\"PropertyId\" IS NULL AND \"ShortStayListingId\" IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_ShortStayFavorites_ShortStayListingId",
                table: "ShortStayFavorites",
                column: "ShortStayListingId");

            migrationBuilder.AddForeignKey(
                name: "FK_ListingReports_ShortStayListings_ShortStayListingId",
                table: "ListingReports",
                column: "ShortStayListingId",
                principalTable: "ShortStayListings",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ListingReports_ShortStayListings_ShortStayListingId",
                table: "ListingReports");

            migrationBuilder.DropTable(
                name: "ShortStayFavorites");

            migrationBuilder.DropIndex(
                name: "IX_ListingReports_OpenPerReporterAndShortStay",
                table: "ListingReports");

            migrationBuilder.DropIndex(
                name: "IX_ListingReports_ShortStayListingId_CreatedAt",
                table: "ListingReports");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ListingReports_OneListing",
                table: "ListingReports");

            migrationBuilder.DropColumn(
                name: "ShortStayListingId",
                table: "ListingReports");

            migrationBuilder.AlterColumn<Guid>(
                name: "PropertyId",
                table: "ListingReports",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
