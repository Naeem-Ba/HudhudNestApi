using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAgencyBranches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AgencyBranches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IsMain = table.Column<bool>(type: "boolean", nullable: false),
                    GovernorateId = table.Column<int>(type: "integer", nullable: false),
                    DistrictId = table.Column<int>(type: "integer", nullable: true),
                    NeighborhoodId = table.Column<int>(type: "integer", nullable: true),
                    Address = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ContactPhone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Latitude = table.Column<decimal>(type: "numeric(9,6)", nullable: true),
                    Longitude = table.Column<decimal>(type: "numeric(9,6)", nullable: true),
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
                    table.PrimaryKey("PK_AgencyBranches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AgencyBranches_Agencies_AgencyId",
                        column: x => x.AgencyId,
                        principalTable: "Agencies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AgencyBranches_Districts_DistrictId",
                        column: x => x.DistrictId,
                        principalTable: "Districts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AgencyBranches_Governorates_GovernorateId",
                        column: x => x.GovernorateId,
                        principalTable: "Governorates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AgencyBranches_Neighborhoods_NeighborhoodId",
                        column: x => x.NeighborhoodId,
                        principalTable: "Neighborhoods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AgencyBranches_AgencyId",
                table: "AgencyBranches",
                column: "AgencyId",
                filter: "NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_AgencyBranches_DistrictId",
                table: "AgencyBranches",
                column: "DistrictId",
                filter: "NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_AgencyBranches_GovernorateId",
                table: "AgencyBranches",
                column: "GovernorateId",
                filter: "NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_AgencyBranches_NeighborhoodId",
                table: "AgencyBranches",
                column: "NeighborhoodId",
                filter: "NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "UX_AgencyBranches_AgencyId_Main",
                table: "AgencyBranches",
                columns: new[] { "AgencyId", "IsMain" },
                unique: true,
                filter: "\"IsMain\" AND NOT \"IsDeleted\"");

            // The point used by "offices near me": generated from Latitude/Longitude like Properties.GeoLocation, so no
            // write path can leave it stale, with a GiST index over the branches that can be found (not deleted, placed).
            migrationBuilder.Sql("""
                ALTER TABLE "AgencyBranches"
                ADD COLUMN IF NOT EXISTS "GeoLocation" geography(Point, 4326)
                GENERATED ALWAYS AS (
                    CASE
                        WHEN "Latitude" IS NOT NULL AND "Longitude" IS NOT NULL
                        THEN ST_SetSRID(ST_MakePoint("Longitude", "Latitude"), 4326)::geography
                        ELSE NULL
                    END
                ) STORED;
                """);

            migrationBuilder.Sql("""
                CREATE INDEX IF NOT EXISTS "IX_AgencyBranches_GeoLocation"
                ON "AgencyBranches" USING GIST ("GeoLocation")
                WHERE NOT "IsDeleted" AND "GeoLocation" IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AgencyBranches");
        }
    }
}
