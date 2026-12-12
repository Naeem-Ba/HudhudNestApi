using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddServiceReviewCriteriaAndReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ProfessionalismRating",
                table: "ServiceReviews",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PunctualityRating",
                table: "ServiceReviews",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QualityRating",
                table: "ServiceReviews",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ResponsivenessRating",
                table: "ServiceReviews",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ValueRating",
                table: "ServiceReviews",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ServiceReviewReports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ServiceReviewId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReporterId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<int>(type: "integer", nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ResolvedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResolvedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ResolutionNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServiceReviewReports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ServiceReviewReports_ServiceReviews_ServiceReviewId",
                        column: x => x.ServiceReviewId,
                        principalTable: "ServiceReviews",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ServiceReviewReports_UserAccounts_ReporterId",
                        column: x => x.ReporterId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_ServiceReviews_ProfessionalismRating",
                table: "ServiceReviews",
                sql: "\"ProfessionalismRating\" IS NULL OR \"ProfessionalismRating\" BETWEEN 1 AND 5");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ServiceReviews_PunctualityRating",
                table: "ServiceReviews",
                sql: "\"PunctualityRating\" IS NULL OR \"PunctualityRating\" BETWEEN 1 AND 5");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ServiceReviews_QualityRating",
                table: "ServiceReviews",
                sql: "\"QualityRating\" IS NULL OR \"QualityRating\" BETWEEN 1 AND 5");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ServiceReviews_ResponsivenessRating",
                table: "ServiceReviews",
                sql: "\"ResponsivenessRating\" IS NULL OR \"ResponsivenessRating\" BETWEEN 1 AND 5");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ServiceReviews_ValueRating",
                table: "ServiceReviews",
                sql: "\"ValueRating\" IS NULL OR \"ValueRating\" BETWEEN 1 AND 5");

            migrationBuilder.CreateIndex(
                name: "IX_ServiceReviewReports_ReporterId",
                table: "ServiceReviewReports",
                column: "ReporterId");

            migrationBuilder.CreateIndex(
                name: "IX_ServiceReviewReports_Review_Reporter",
                table: "ServiceReviewReports",
                columns: new[] { "ServiceReviewId", "ReporterId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_ServiceReviewReports_Status_CreatedAt",
                table: "ServiceReviewReports",
                columns: new[] { "Status", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ServiceReviewReports");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ServiceReviews_ProfessionalismRating",
                table: "ServiceReviews");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ServiceReviews_PunctualityRating",
                table: "ServiceReviews");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ServiceReviews_QualityRating",
                table: "ServiceReviews");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ServiceReviews_ResponsivenessRating",
                table: "ServiceReviews");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ServiceReviews_ValueRating",
                table: "ServiceReviews");

            migrationBuilder.DropColumn(
                name: "ProfessionalismRating",
                table: "ServiceReviews");

            migrationBuilder.DropColumn(
                name: "PunctualityRating",
                table: "ServiceReviews");

            migrationBuilder.DropColumn(
                name: "QualityRating",
                table: "ServiceReviews");

            migrationBuilder.DropColumn(
                name: "ResponsivenessRating",
                table: "ServiceReviews");

            migrationBuilder.DropColumn(
                name: "ValueRating",
                table: "ServiceReviews");
        }
    }
}
