using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFoundingOffices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FoundingOfficeBadges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FirstGrantedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    GrantedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    GrantedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    GrantedGovernorateId = table.Column<int>(type: "integer", nullable: true),
                    GrantCount = table.Column<int>(type: "integer", nullable: false),
                    RevokedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    RevokedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    RevocationReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundingOfficeBadges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FoundingOfficeBadges_Agencies_AgencyId",
                        column: x => x.AgencyId,
                        principalTable: "Agencies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FoundingOfficeBadges_Governorates_GrantedGovernorateId",
                        column: x => x.GrantedGovernorateId,
                        principalTable: "Governorates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FoundingOfficeBadges_UserAccounts_GrantedByUserId",
                        column: x => x.GrantedByUserId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FoundingOfficeBadges_UserAccounts_RevokedByUserId",
                        column: x => x.RevokedByUserId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FoundingOfficeEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    GovernorateIdAtTime = table.Column<int>(type: "integer", nullable: true),
                    DistrictIdAtTime = table.Column<int>(type: "integer", nullable: true),
                    OfficeNameAtTime = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundingOfficeEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FoundingOfficeEvents_Agencies_AgencyId",
                        column: x => x.AgencyId,
                        principalTable: "Agencies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FoundingOfficeEvents_Districts_DistrictIdAtTime",
                        column: x => x.DistrictIdAtTime,
                        principalTable: "Districts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FoundingOfficeEvents_Governorates_GovernorateIdAtTime",
                        column: x => x.GovernorateIdAtTime,
                        principalTable: "Governorates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FoundingOfficeEvents_UserAccounts_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FoundingOfficeRegionalTargets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GovernorateId = table.Column<int>(type: "integer", nullable: false),
                    TargetCount = table.Column<int>(type: "integer", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundingOfficeRegionalTargets", x => x.Id);
                    table.CheckConstraint("CK_FoundingOfficeRegionalTargets_TargetCount", "\"TargetCount\" IS NULL OR \"TargetCount\" >= 1");
                    table.ForeignKey(
                        name: "FK_FoundingOfficeRegionalTargets_Governorates_GovernorateId",
                        column: x => x.GovernorateId,
                        principalTable: "Governorates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FoundingOfficeRegionalTargets_UserAccounts_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FoundingOfficeBadges_GrantedByUserId",
                table: "FoundingOfficeBadges",
                column: "GrantedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_FoundingOfficeBadges_GrantedGovernorateId",
                table: "FoundingOfficeBadges",
                column: "GrantedGovernorateId");

            migrationBuilder.CreateIndex(
                name: "IX_FoundingOfficeBadges_RevokedByUserId",
                table: "FoundingOfficeBadges",
                column: "RevokedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_FoundingOfficeBadges_Status_GrantedAt",
                table: "FoundingOfficeBadges",
                columns: new[] { "Status", "GrantedAt" });

            migrationBuilder.CreateIndex(
                name: "UX_FoundingOfficeBadges_AgencyId",
                table: "FoundingOfficeBadges",
                column: "AgencyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FoundingOfficeEvents_ActorUserId",
                table: "FoundingOfficeEvents",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_FoundingOfficeEvents_AgencyId_CreatedAt",
                table: "FoundingOfficeEvents",
                columns: new[] { "AgencyId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundingOfficeEvents_DistrictIdAtTime",
                table: "FoundingOfficeEvents",
                column: "DistrictIdAtTime");

            migrationBuilder.CreateIndex(
                name: "IX_FoundingOfficeEvents_GovernorateIdAtTime",
                table: "FoundingOfficeEvents",
                column: "GovernorateIdAtTime");

            migrationBuilder.CreateIndex(
                name: "IX_FoundingOfficeEvents_Type_CreatedAt",
                table: "FoundingOfficeEvents",
                columns: new[] { "Type", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundingOfficeEvents_Type_GovernorateIdAtTime",
                table: "FoundingOfficeEvents",
                columns: new[] { "Type", "GovernorateIdAtTime" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundingOfficeRegionalTargets_UpdatedByUserId",
                table: "FoundingOfficeRegionalTargets",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_FoundingOfficeRegionalTargets_GovernorateId",
                table: "FoundingOfficeRegionalTargets",
                column: "GovernorateId",
                unique: true);

            // The history is append-only: the application has no update or delete path, and the database refuses one too,
            // so an administrator with SQL access cannot quietly rewrite who granted or withdrew a badge.
            // TRUNCATE (test cleanup, restore) is not a row operation and is not blocked.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION "FoundingOfficeEvents_AppendOnly"() RETURNS trigger AS $$
                BEGIN
                    RAISE EXCEPTION 'FoundingOfficeEvents is append-only: % is not allowed', TG_OP
                        USING ERRCODE = 'restrict_violation';
                END;
                $$ LANGUAGE plpgsql;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER "TR_FoundingOfficeEvents_AppendOnly"
                BEFORE UPDATE OR DELETE ON "FoundingOfficeEvents"
                FOR EACH ROW EXECUTE FUNCTION "FoundingOfficeEvents_AppendOnly"();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DROP TRIGGER IF EXISTS "TR_FoundingOfficeEvents_AppendOnly" ON "FoundingOfficeEvents";""");
            migrationBuilder.Sql("""DROP FUNCTION IF EXISTS "FoundingOfficeEvents_AppendOnly"();""");

            migrationBuilder.DropTable(
                name: "FoundingOfficeBadges");

            migrationBuilder.DropTable(
                name: "FoundingOfficeEvents");

            migrationBuilder.DropTable(
                name: "FoundingOfficeRegionalTargets");
        }
    }
}
