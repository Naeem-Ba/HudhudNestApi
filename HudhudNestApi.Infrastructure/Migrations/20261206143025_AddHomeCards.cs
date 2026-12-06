using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddHomeCards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "HomeCards",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Priority = table.Column<int>(type: "integer", nullable: false),
                    StartsAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    EndsAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    TimeZoneId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AccountAudience = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Intents = table.Column<int>(type: "integer", nullable: false),
                    TargetGovernorateIds = table.Column<List<int>>(type: "integer[]", nullable: false, defaultValueSql: "'{}'::integer[]"),
                    Badge = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    ImageUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ImagePublicId = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    LinkUrl = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ShowCta = table.Column<bool>(type: "boolean", nullable: false),
                    PublishedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    PausedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ArchivedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HomeCards", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "HomeCardEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HomeCardId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    ViewerHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    OccurredAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    Language = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    Device = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    GovernorateId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HomeCardEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_HomeCardEvents_HomeCards_HomeCardId",
                        column: x => x.HomeCardId,
                        principalTable: "HomeCards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "HomeCardTranslations",
                columns: table => new
                {
                    HomeCardId = table.Column<Guid>(type: "uuid", nullable: false),
                    Language = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    Title = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Description = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                    CtaLabel = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HomeCardTranslations", x => new { x.HomeCardId, x.Language });
                    table.ForeignKey(
                        name: "FK_HomeCardTranslations_HomeCards_HomeCardId",
                        column: x => x.HomeCardId,
                        principalTable: "HomeCards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_HomeCardEvents_Card_Time",
                table: "HomeCardEvents",
                columns: new[] { "HomeCardId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "UX_HomeCardEvents_Dedupe",
                table: "HomeCardEvents",
                columns: new[] { "HomeCardId", "Kind", "ViewerHash", "Day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HomeCards_Live",
                table: "HomeCards",
                columns: new[] { "StartsAtUtc", "EndsAtUtc" },
                filter: "\"Status\" = 'Published' AND \"IsDeleted\" = FALSE");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HomeCardEvents");

            migrationBuilder.DropTable(
                name: "HomeCardTranslations");

            migrationBuilder.DropTable(
                name: "HomeCards");
        }
    }
}
