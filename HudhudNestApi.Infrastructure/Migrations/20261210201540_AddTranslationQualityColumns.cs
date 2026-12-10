using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTranslationQualityColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "GlossaryVersion",
                table: "ListingTranslations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "QualityCheckedAt",
                table: "ListingTranslations",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QualityDetails",
                table: "ListingTranslations",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QualityStatus",
                table: "ListingTranslations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QualityVersion",
                table: "ListingTranslations",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ListingTranslations_QualityStatus_Flagged",
                table: "ListingTranslations",
                column: "QualityStatus",
                filter: "\"QualityStatus\" IN (2, 3, 4)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ListingTranslations_QualityStatus",
                table: "ListingTranslations",
                sql: "\"QualityStatus\" IS NULL OR \"QualityStatus\" IN (1, 2, 3, 4)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ListingTranslations_QualityStatus_Flagged",
                table: "ListingTranslations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ListingTranslations_QualityStatus",
                table: "ListingTranslations");

            migrationBuilder.DropColumn(
                name: "GlossaryVersion",
                table: "ListingTranslations");

            migrationBuilder.DropColumn(
                name: "QualityCheckedAt",
                table: "ListingTranslations");

            migrationBuilder.DropColumn(
                name: "QualityDetails",
                table: "ListingTranslations");

            migrationBuilder.DropColumn(
                name: "QualityStatus",
                table: "ListingTranslations");

            migrationBuilder.DropColumn(
                name: "QualityVersion",
                table: "ListingTranslations");
        }
    }
}
