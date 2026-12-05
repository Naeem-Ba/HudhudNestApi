using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPublicLeadsAndSocialLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AcceptsBuyLeads",
                table: "Agencies",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "AcceptsRentLeads",
                table: "Agencies",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LeadsBlockedAt",
                table: "Agencies",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LeadsBlockedByUserId",
                table: "Agencies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LeadsBlockedReason",
                table: "Agencies",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AgencyCoverageAreas",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    GovernorateId = table.Column<int>(type: "integer", nullable: false),
                    DistrictId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgencyCoverageAreas", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AgencyCoverageAreas_Agencies_AgencyId",
                        column: x => x.AgencyId,
                        principalTable: "Agencies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AgencyCoverageAreas_Districts_DistrictId",
                        column: x => x.DistrictId,
                        principalTable: "Districts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AgencyCoverageAreas_Governorates_GovernorateId",
                        column: x => x.GovernorateId,
                        principalTable: "Governorates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PublicLeads",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReferenceCode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    FullName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    PhoneE164 = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PreferredContact = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    ContactTime = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    GovernorateId = table.Column<int>(type: "integer", nullable: true),
                    DistrictId = table.Column<int>(type: "integer", nullable: true),
                    NeighborhoodId = table.Column<int>(type: "integer", nullable: true),
                    PropertyId = table.Column<Guid>(type: "uuid", nullable: true),
                    PropertyTypeId = table.Column<int>(type: "integer", nullable: true),
                    BudgetMin = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    BudgetMax = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    CurrencyCode = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    Details = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    PersonsCount = table.Column<int>(type: "integer", nullable: true),
                    RentMonths = table.Column<int>(type: "integer", nullable: true),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Language = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                    PrivacyConsentAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    MarketingConsent = table.Column<bool>(type: "boolean", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ClientKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DistributedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    DistributionRounds = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("PK_PublicLeads", x => x.Id);
                    table.CheckConstraint("CK_PublicLeads_Budget", "(\"BudgetMin\" IS NULL OR \"BudgetMin\" >= 0) AND (\"BudgetMax\" IS NULL OR \"BudgetMax\" >= 0) AND (\"BudgetMin\" IS NULL OR \"BudgetMax\" IS NULL OR \"BudgetMin\" <= \"BudgetMax\")");
                    table.CheckConstraint("CK_PublicLeads_Place", "\"GovernorateId\" IS NOT NULL OR \"PropertyId\" IS NOT NULL");
                    table.ForeignKey(
                        name: "FK_PublicLeads_Districts_DistrictId",
                        column: x => x.DistrictId,
                        principalTable: "Districts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PublicLeads_Governorates_GovernorateId",
                        column: x => x.GovernorateId,
                        principalTable: "Governorates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PublicLeads_Neighborhoods_NeighborhoodId",
                        column: x => x.NeighborhoodId,
                        principalTable: "Neighborhoods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PublicLeads_Properties_PropertyId",
                        column: x => x.PropertyId,
                        principalTable: "Properties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PublicLeads_UserAccounts_UserId",
                        column: x => x.UserId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SiteSocialLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Platform = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Url = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("PK_SiteSocialLinks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LeadAssignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    MatchLevel = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Rank = table.Column<int>(type: "integer", nullable: false),
                    Round = table.Column<int>(type: "integer", nullable: false),
                    ViewedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ViewedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    FirstContactedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ClosedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LastOutcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    NotifiedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    NotifyAttempts = table.Column<int>(type: "integer", nullable: false),
                    NotifyLastError = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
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
                    table.PrimaryKey("PK_LeadAssignments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LeadAssignments_Agencies_AgencyId",
                        column: x => x.AgencyId,
                        principalTable: "Agencies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeadAssignments_PublicLeads_LeadId",
                        column: x => x.LeadId,
                        principalTable: "PublicLeads",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeadAssignments_UserAccounts_ViewedByUserId",
                        column: x => x.ViewedByUserId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeadAssignmentNotes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AssignmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeadAssignmentNotes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LeadAssignmentNotes_LeadAssignments_AssignmentId",
                        column: x => x.AssignmentId,
                        principalTable: "LeadAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeadAssignmentNotes_UserAccounts_AuthorUserId",
                        column: x => x.AuthorUserId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeadStatusEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AssignmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    FromStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ToStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeadStatusEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LeadStatusEvents_LeadAssignments_AssignmentId",
                        column: x => x.AssignmentId,
                        principalTable: "LeadAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeadStatusEvents_UserAccounts_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Agencies_LeadsBlockedByUserId",
                table: "Agencies",
                column: "LeadsBlockedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AgencyCoverageAreas_DistrictId",
                table: "AgencyCoverageAreas",
                column: "DistrictId");

            migrationBuilder.CreateIndex(
                name: "IX_AgencyCoverageAreas_Gov_District",
                table: "AgencyCoverageAreas",
                columns: new[] { "GovernorateId", "DistrictId" });

            migrationBuilder.CreateIndex(
                name: "UX_AgencyCoverageAreas_Agency_Gov_District",
                table: "AgencyCoverageAreas",
                columns: new[] { "AgencyId", "GovernorateId", "DistrictId" },
                unique: true,
                filter: "\"DistrictId\" IS NOT NULL AND NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "UX_AgencyCoverageAreas_Agency_Gov_Whole",
                table: "AgencyCoverageAreas",
                columns: new[] { "AgencyId", "GovernorateId" },
                unique: true,
                filter: "\"DistrictId\" IS NULL AND NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_LeadAssignmentNotes_Assignment_CreatedAt",
                table: "LeadAssignmentNotes",
                columns: new[] { "AssignmentId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_LeadAssignmentNotes_AuthorUserId",
                table: "LeadAssignmentNotes",
                column: "AuthorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_LeadAssignments_Agency_Status_CreatedAt",
                table: "LeadAssignments",
                columns: new[] { "AgencyId", "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_LeadAssignments_Unnotified",
                table: "LeadAssignments",
                column: "CreatedAt",
                filter: "\"NotifiedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LeadAssignments_ViewedByUserId",
                table: "LeadAssignments",
                column: "ViewedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_LeadAssignments_Lead_Agency",
                table: "LeadAssignments",
                columns: new[] { "LeadId", "AgencyId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeadStatusEvents_ActorUserId",
                table: "LeadStatusEvents",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_LeadStatusEvents_Assignment_CreatedAt",
                table: "LeadStatusEvents",
                columns: new[] { "AssignmentId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PublicLeads_ClientKeyHash_CreatedAt",
                table: "PublicLeads",
                columns: new[] { "ClientKeyHash", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PublicLeads_DistrictId",
                table: "PublicLeads",
                column: "DistrictId");

            migrationBuilder.CreateIndex(
                name: "IX_PublicLeads_GovernorateId_CreatedAt",
                table: "PublicLeads",
                columns: new[] { "GovernorateId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PublicLeads_Kind_CreatedAt",
                table: "PublicLeads",
                columns: new[] { "Kind", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PublicLeads_NeighborhoodId",
                table: "PublicLeads",
                column: "NeighborhoodId");

            migrationBuilder.CreateIndex(
                name: "IX_PublicLeads_Phone_CreatedAt",
                table: "PublicLeads",
                columns: new[] { "PhoneE164", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PublicLeads_PropertyId",
                table: "PublicLeads",
                column: "PropertyId");

            migrationBuilder.CreateIndex(
                name: "IX_PublicLeads_Status_CreatedAt",
                table: "PublicLeads",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PublicLeads_UserId",
                table: "PublicLeads",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UX_PublicLeads_IdempotencyKey",
                table: "PublicLeads",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_PublicLeads_ReferenceCode",
                table: "PublicLeads",
                column: "ReferenceCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_SiteSocialLinks_Platform",
                table: "SiteSocialLinks",
                column: "Platform",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Agencies_UserAccounts_LeadsBlockedByUserId",
                table: "Agencies",
                column: "LeadsBlockedByUserId",
                principalTable: "UserAccounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Agencies_UserAccounts_LeadsBlockedByUserId",
                table: "Agencies");

            migrationBuilder.DropTable(
                name: "AgencyCoverageAreas");

            migrationBuilder.DropTable(
                name: "LeadAssignmentNotes");

            migrationBuilder.DropTable(
                name: "LeadStatusEvents");

            migrationBuilder.DropTable(
                name: "SiteSocialLinks");

            migrationBuilder.DropTable(
                name: "LeadAssignments");

            migrationBuilder.DropTable(
                name: "PublicLeads");

            migrationBuilder.DropIndex(
                name: "IX_Agencies_LeadsBlockedByUserId",
                table: "Agencies");

            migrationBuilder.DropColumn(
                name: "AcceptsBuyLeads",
                table: "Agencies");

            migrationBuilder.DropColumn(
                name: "AcceptsRentLeads",
                table: "Agencies");

            migrationBuilder.DropColumn(
                name: "LeadsBlockedAt",
                table: "Agencies");

            migrationBuilder.DropColumn(
                name: "LeadsBlockedByUserId",
                table: "Agencies");

            migrationBuilder.DropColumn(
                name: "LeadsBlockedReason",
                table: "Agencies");
        }
    }
}
