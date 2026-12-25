using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <summary>
    /// Regional administration P1, closure round: access requests that need two central administrators, referrals of a
    /// central administrator (no assignment), and a database rule that keeps the listings of a suspended office off the
    /// site on every path. No existing row is changed.
    /// </summary>
    public partial class AddAdministrativeAccessRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "AssignmentId",
                table: "ConflictOfInterestReferrals",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.CreateTable(
                name: "AdministrativeAccessRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    AssignmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    OpenedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    FirstMethod = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    FirstReference = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    OpenedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    ApprovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    SecondMethod = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    SecondReference = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ReplacesAssignmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    RestoresAssignment = table.Column<bool>(type: "boolean", nullable: false),
                    PermitHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    PermitExpiresAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    FailedAttempts = table.Column<int>(type: "integer", nullable: false),
                    EndedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    EndReasonCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdministrativeAccessRequests", x => x.Id);
                    table.CheckConstraint("CK_AccessRequest_Ended", "(\"Status\" IN ('Completed', 'Cancelled')) = (\"EndedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_AccessRequest_Permit", "\"Status\" NOT IN ('Approved', 'Completed') OR (\"ApprovedByUserId\" IS NOT NULL AND \"ApprovedAt\" IS NOT NULL AND \"PermitHash\" IS NOT NULL AND \"PermitExpiresAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_AccessRequest_Status", "\"Status\" IN ('AwaitingSecondApproval', 'Approved', 'Completed', 'Cancelled')");
                    table.CheckConstraint("CK_AccessRequest_TwoPeople", "\"OpenedByUserId\" <> \"UserId\" AND (\"ApprovedByUserId\" IS NULL OR (\"ApprovedByUserId\" <> \"OpenedByUserId\" AND \"ApprovedByUserId\" <> \"UserId\"))");
                    table.ForeignKey(
                        name: "FK_AdministrativeAccessRequests_AdministrativeAssignments_Assi~",
                        column: x => x.AssignmentId,
                        principalTable: "AdministrativeAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdministrativeAccessRequests_AdministrativeAssignments_Repl~",
                        column: x => x.ReplacesAssignmentId,
                        principalTable: "AdministrativeAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeAccessRequests_OpenPerAssignment",
                table: "AdministrativeAccessRequests",
                column: "AssignmentId",
                unique: true,
                filter: "\"Status\" IN ('AwaitingSecondApproval', 'Approved')");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeAccessRequests_Queue",
                table: "AdministrativeAccessRequests",
                columns: new[] { "Status", "OpenedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeAccessRequests_ReplacesAssignmentId",
                table: "AdministrativeAccessRequests",
                column: "ReplacesAssignmentId");

            // Suspending an office locks its row, then hides its listings. Whoever publishes at the same moment waits here
            // for that commit and is refused. A volatile function sees what was committed while it waited.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION "Listings_OfficeNotSuspended"() RETURNS trigger AS $$
                BEGIN
                    PERFORM 1 FROM "Agencies" WHERE "Id" = NEW."AgencyId" FOR SHARE;
                    IF EXISTS (SELECT 1 FROM "AdministrativeRestrictions" r
                               WHERE r."AgencyId" = NEW."AgencyId" AND r."LiftedAt" IS NULL) THEN
                        RAISE EXCEPTION 'The office % is suspended', NEW."AgencyId"
                            USING ERRCODE = 'check_violation', CONSTRAINT = 'CK_Listings_OfficeNotSuspended';
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;
                """);
            foreach (var table in ListingTables)
                // Only what newly appears under the office. An ordinary edit of a published listing must not lock the office:
                // a suspension locks the office first and the listing second, and the two would wait for each other.
                migrationBuilder.Sql($"""
                    CREATE TRIGGER "TR_{table}_OfficeNotSuspended_Insert"
                    BEFORE INSERT ON "{table}"
                    FOR EACH ROW WHEN (NEW."IsPublished" AND NEW."AgencyId" IS NOT NULL)
                    EXECUTE FUNCTION "Listings_OfficeNotSuspended"();
                    CREATE TRIGGER "TR_{table}_OfficeNotSuspended_Update"
                    BEFORE UPDATE OF "IsPublished", "AgencyId" ON "{table}"
                    FOR EACH ROW WHEN (NEW."IsPublished" AND NEW."AgencyId" IS NOT NULL
                        AND (NOT OLD."IsPublished" OR OLD."AgencyId" IS DISTINCT FROM NEW."AgencyId"))
                    EXECUTE FUNCTION "Listings_OfficeNotSuspended"();
                    """);
        }

        private static readonly string[] ListingTables = ["Properties", "ShortStayListings"];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in ListingTables)
                migrationBuilder.Sql($"""
                    DROP TRIGGER IF EXISTS "TR_{table}_OfficeNotSuspended_Insert" ON "{table}";
                    DROP TRIGGER IF EXISTS "TR_{table}_OfficeNotSuspended_Update" ON "{table}";
                    """);
            migrationBuilder.Sql("""DROP FUNCTION IF EXISTS "Listings_OfficeNotSuspended"();""");

            migrationBuilder.DropTable(
                name: "AdministrativeAccessRequests");

            migrationBuilder.AlterColumn<Guid>(
                name: "AssignmentId",
                table: "ConflictOfInterestReferrals",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
