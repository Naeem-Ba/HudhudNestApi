using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLeadClosureAndLifecycleEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ClosedAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClosedReason",
                table: "PublicLeads",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CompletionDisputedAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CompletionReportedAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CustomerClosedAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CustomerConfirmedCompletionAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CustomerConfirmedContactAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CustomerOutcome",
                table: "PublicLeads",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "GraceEndsAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReopenCount",
                table: "PublicLeads",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReopenedAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CompletionReportedAt",
                table: "LeadAssignments",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LeadLifecycleEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Source = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: true),
                    FromState = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ToState = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeadLifecycleEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LeadLifecycleEvents_PublicLeads_LeadId",
                        column: x => x.LeadId,
                        principalTable: "PublicLeads",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeadLifecycleEvents_UserAccounts_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PublicLeads_GraceEndsAt_Open",
                table: "PublicLeads",
                column: "GraceEndsAt",
                filter: "\"GraceEndsAt\" IS NOT NULL AND \"ClosedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LeadLifecycleEvents_ActorUserId",
                table: "LeadLifecycleEvents",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_LeadLifecycleEvents_Lead_CreatedAt",
                table: "LeadLifecycleEvents",
                columns: new[] { "LeadId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LeadLifecycleEvents");

            migrationBuilder.DropIndex(
                name: "IX_PublicLeads_GraceEndsAt_Open",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "ClosedAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "ClosedReason",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "CompletionDisputedAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "CompletionReportedAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "CustomerClosedAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "CustomerConfirmedCompletionAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "CustomerConfirmedContactAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "CustomerOutcome",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "GraceEndsAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "ReopenCount",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "ReopenedAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "CompletionReportedAt",
                table: "LeadAssignments");
        }
    }
}
