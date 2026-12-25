using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRegionalAdministration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "AdministrativeDecisionNumberSeq");

            migrationBuilder.AddColumn<int>(
                name: "HeadquartersGovernorateId",
                table: "ServiceProviders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HeadquartersGovernorateId",
                table: "ServiceProviderApplications",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ApprovalDecidedAt",
                table: "Agencies",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalStatus",
                table: "Agencies",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValueSql: "'Approved'");

            // Agencies.xmin is a PostgreSQL system column: it exists already, so there is nothing to add or drop.

            migrationBuilder.CreateTable(
                name: "AdministrativeAssignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    GovernorateId = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ActivatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    EndedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    EndReasonCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    AssignedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReplacedByAssignmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    DetectedInterests = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    InterestsAcknowledged = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdministrativeAssignments", x => x.Id);
                    table.CheckConstraint("CK_AdminAssign_Active", "\"Status\" <> 'Active' OR \"ActivatedAt\" IS NOT NULL");
                    table.CheckConstraint("CK_AdminAssign_Ended", "(\"Status\" IN ('Revoked', 'Replaced')) = (\"EndedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_AdminAssign_Interests", "\"DetectedInterests\" IS NULL OR \"InterestsAcknowledged\"");
                    table.CheckConstraint("CK_AdminAssign_Repl", "\"Status\" <> 'Replaced' OR \"ReplacedByAssignmentId\" IS NOT NULL");
                    table.CheckConstraint("CK_AdminAssign_Self", "\"AssignedByUserId\" <> \"UserId\"");
                    table.CheckConstraint("CK_AdminAssign_Status", "\"Status\" IN ('Pending', 'Active', 'Suspended', 'Revoked', 'Replaced')");
                    table.ForeignKey(
                        name: "FK_AdministrativeAssignments_AdministrativeAssignments_Replace~",
                        column: x => x.ReplacedByAssignmentId,
                        principalTable: "AdministrativeAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdministrativeAssignments_Governorates_GovernorateId",
                        column: x => x.GovernorateId,
                        principalTable: "Governorates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdministrativeAssignments_UserAccounts_UserId",
                        column: x => x.UserId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ModerationCases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PropertyId = table.Column<Guid>(type: "uuid", nullable: true),
                    ShortStayListingId = table.Column<Guid>(type: "uuid", nullable: true),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: true),
                    ServiceProviderId = table.Column<Guid>(type: "uuid", nullable: true),
                    Trigger = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CentralReason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    RiskTier = table.Column<short>(type: "smallint", nullable: false),
                    RiskScore = table.Column<int>(type: "integer", nullable: false),
                    RiskSignals = table.Column<string>(type: "jsonb", nullable: false),
                    RulesVersion = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DueAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    AssignedToUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DecisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    ClosedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModerationCases", x => x.Id);
                    table.CheckConstraint("CK_ModerationCase_OneTarget", "num_nonnulls(\"PropertyId\", \"ShortStayListingId\", \"AgencyId\", \"ServiceProviderId\") = 1");
                    table.ForeignKey(
                        name: "FK_ModerationCases_Agencies_AgencyId",
                        column: x => x.AgencyId,
                        principalTable: "Agencies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ModerationCases_Properties_PropertyId",
                        column: x => x.PropertyId,
                        principalTable: "Properties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ModerationCases_ServiceProviders_ServiceProviderId",
                        column: x => x.ServiceProviderId,
                        principalTable: "ServiceProviders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ModerationCases_ShortStayListings_ShortStayListingId",
                        column: x => x.ShortStayListingId,
                        principalTable: "ShortStayListings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AdministrativeDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('\"AdministrativeDecisionNumberSeq\"')"),
                    OccurredAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorRole = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ActorAssignmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ScopeGovernorateId = table.Column<int>(type: "integer", nullable: true),
                    Action = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ResourceType = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    ResourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ResourceGovernorateId = table.Column<int>(type: "integer", nullable: true),
                    PreviousState = table.Column<string>(type: "jsonb", nullable: false),
                    NewState = table.Column<string>(type: "jsonb", nullable: false),
                    ReasonCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CorrelationId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    OverridesDecisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    IdempotencyKey = table.Column<Guid>(type: "uuid", nullable: true),
                    RequestHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdministrativeDecisions", x => x.Id);
                    table.CheckConstraint("CK_AdminDecision_Idempotency", "(\"IdempotencyKey\" IS NULL) = (\"RequestHash\" IS NULL)");
                    table.CheckConstraint("CK_AdminDecision_ProvinceActor", "\"ActorRole\" <> 'ProvinceAdmin' OR (\"ActorAssignmentId\" IS NOT NULL AND \"ScopeGovernorateId\" IS NOT NULL)");
                    table.CheckConstraint("CK_AdminDecision_ProvinceScope", "\"ActorRole\" <> 'ProvinceAdmin' OR (\"ResourceGovernorateId\" IS NOT NULL AND \"ResourceGovernorateId\" = \"ScopeGovernorateId\")");
                    table.CheckConstraint("CK_AdminDecision_Role", "\"ActorRole\" IN ('Admin', 'ProvinceAdmin', 'System')");
                    table.ForeignKey(
                        name: "FK_AdministrativeDecisions_AdministrativeAssignments_ActorAssi~",
                        column: x => x.ActorAssignmentId,
                        principalTable: "AdministrativeAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdministrativeDecisions_AdministrativeDecisions_OverridesDe~",
                        column: x => x.OverridesDecisionId,
                        principalTable: "AdministrativeDecisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdministrativeDecisions_Governorates_ScopeGovernorateId",
                        column: x => x.ScopeGovernorateId,
                        principalTable: "Governorates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdministrativeDecisions_ModerationCases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "ModerationCases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AdministrativeDecisionReasons",
                columns: table => new
                {
                    DecisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReasonText = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    RedactedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdministrativeDecisionReasons", x => x.DecisionId);
                    table.ForeignKey(
                        name: "FK_AdministrativeDecisionReasons_AdministrativeDecisions_Decis~",
                        column: x => x.DecisionId,
                        principalTable: "AdministrativeDecisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AdministrativeRestrictions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PropertyId = table.Column<Guid>(type: "uuid", nullable: true),
                    ShortStayListingId = table.Column<Guid>(type: "uuid", nullable: true),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: true),
                    ServiceProviderId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Authority = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ReasonCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ImposedByDecisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    WasPublishedBefore = table.Column<bool>(type: "boolean", nullable: true),
                    IsLegacy = table.Column<bool>(type: "boolean", nullable: false),
                    ImposedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    LiftedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LiftedByDecisionId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdministrativeRestrictions", x => x.Id);
                    table.CheckConstraint("CK_AdminRestriction_Decision", "\"Authority\" = 'System' OR \"ImposedByDecisionId\" IS NOT NULL OR \"IsLegacy\"");
                    table.CheckConstraint("CK_AdminRestriction_OneTarget", "num_nonnulls(\"PropertyId\", \"ShortStayListingId\", \"AgencyId\", \"ServiceProviderId\") = 1");
                    table.ForeignKey(
                        name: "FK_AdministrativeRestrictions_AdministrativeDecisions_ImposedB~",
                        column: x => x.ImposedByDecisionId,
                        principalTable: "AdministrativeDecisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdministrativeRestrictions_AdministrativeDecisions_LiftedBy~",
                        column: x => x.LiftedByDecisionId,
                        principalTable: "AdministrativeDecisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdministrativeRestrictions_Agencies_AgencyId",
                        column: x => x.AgencyId,
                        principalTable: "Agencies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdministrativeRestrictions_Properties_PropertyId",
                        column: x => x.PropertyId,
                        principalTable: "Properties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdministrativeRestrictions_ServiceProviders_ServiceProvider~",
                        column: x => x.ServiceProviderId,
                        principalTable: "ServiceProviders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdministrativeRestrictions_ShortStayListings_ShortStayListi~",
                        column: x => x.ShortStayListingId,
                        principalTable: "ShortStayListings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ConflictOfInterestReferrals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ResourceType = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    ResourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssignmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RelationCodes = table.Column<string[]>(type: "text[]", nullable: false),
                    Origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    AttemptedAction = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    ResolvedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ResolvedDecisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConflictOfInterestReferrals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ConflictOfInterestReferrals_AdministrativeAssignments_Assig~",
                        column: x => x.AssignmentId,
                        principalTable: "AdministrativeAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ConflictOfInterestReferrals_AdministrativeDecisions_Resolve~",
                        column: x => x.ResolvedDecisionId,
                        principalTable: "AdministrativeDecisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "JurisdictionChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PropertyId = table.Column<Guid>(type: "uuid", nullable: true),
                    ShortStayListingId = table.Column<Guid>(type: "uuid", nullable: true),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: true),
                    ServiceProviderId = table.Column<Guid>(type: "uuid", nullable: true),
                    FromGovernorateId = table.Column<int>(type: "integer", nullable: true),
                    ToGovernorateId = table.Column<int>(type: "integer", nullable: true),
                    ChangedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActorKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ReasonCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    DecisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    OccurredAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JurisdictionChanges", x => x.Id);
                    table.CheckConstraint("CK_JurisdictionChange_OneTarget", "num_nonnulls(\"PropertyId\", \"ShortStayListingId\", \"AgencyId\", \"ServiceProviderId\") = 1");
                    table.ForeignKey(
                        name: "FK_JurisdictionChanges_AdministrativeDecisions_DecisionId",
                        column: x => x.DecisionId,
                        principalTable: "AdministrativeDecisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JurisdictionChanges_Agencies_AgencyId",
                        column: x => x.AgencyId,
                        principalTable: "Agencies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JurisdictionChanges_Governorates_FromGovernorateId",
                        column: x => x.FromGovernorateId,
                        principalTable: "Governorates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JurisdictionChanges_Governorates_ToGovernorateId",
                        column: x => x.ToGovernorateId,
                        principalTable: "Governorates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JurisdictionChanges_Properties_PropertyId",
                        column: x => x.PropertyId,
                        principalTable: "Properties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JurisdictionChanges_ServiceProviders_ServiceProviderId",
                        column: x => x.ServiceProviderId,
                        principalTable: "ServiceProviders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JurisdictionChanges_ShortStayListings_ShortStayListingId",
                        column: x => x.ShortStayListingId,
                        principalTable: "ShortStayListings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ServiceProviders_HeadquartersGovernorateId",
                table: "ServiceProviders",
                column: "HeadquartersGovernorateId");

            migrationBuilder.CreateIndex(
                name: "IX_ServiceProviderApplications_HeadquartersGovernorateId",
                table: "ServiceProviderApplications",
                column: "HeadquartersGovernorateId");

            migrationBuilder.CreateIndex(
                name: "IX_Agencies_Governorate_Approval",
                table: "Agencies",
                columns: new[] { "GovernorateId", "ApprovalStatus" });

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeAssignments_ActivePrimaryPerGovernorate",
                table: "AdministrativeAssignments",
                column: "GovernorateId",
                unique: true,
                filter: "\"Status\" = 'Active'");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeAssignments_History",
                table: "AdministrativeAssignments",
                columns: new[] { "GovernorateId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeAssignments_OpenPerUser",
                table: "AdministrativeAssignments",
                column: "UserId",
                unique: true,
                filter: "\"Status\" IN ('Pending', 'Active', 'Suspended')");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeAssignments_ReplacedByAssignmentId",
                table: "AdministrativeAssignments",
                column: "ReplacedByAssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeDecisions_ActorAssignmentId",
                table: "AdministrativeDecisions",
                column: "ActorAssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeDecisions_CaseId",
                table: "AdministrativeDecisions",
                column: "CaseId");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeDecisions_Idempotency",
                table: "AdministrativeDecisions",
                columns: new[] { "ActorUserId", "IdempotencyKey" },
                unique: true,
                filter: "\"IdempotencyKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeDecisions_Number",
                table: "AdministrativeDecisions",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeDecisions_Overrides",
                table: "AdministrativeDecisions",
                column: "OverridesDecisionId",
                unique: true,
                filter: "\"OverridesDecisionId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeDecisions_Resource",
                table: "AdministrativeDecisions",
                columns: new[] { "ResourceType", "ResourceId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeDecisions_Scope",
                table: "AdministrativeDecisions",
                columns: new[] { "ScopeGovernorateId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeRestrictions_Active_AgencyId",
                table: "AdministrativeRestrictions",
                columns: new[] { "AgencyId", "Authority", "ReasonCode" },
                unique: true,
                filter: "\"AgencyId\" IS NOT NULL AND \"LiftedAt\" IS NULL AND \"Authority\" = 'System'");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeRestrictions_Active_PropertyId",
                table: "AdministrativeRestrictions",
                columns: new[] { "PropertyId", "Authority", "ReasonCode" },
                unique: true,
                filter: "\"PropertyId\" IS NOT NULL AND \"LiftedAt\" IS NULL AND \"Authority\" = 'System'");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeRestrictions_Active_ServiceProviderId",
                table: "AdministrativeRestrictions",
                columns: new[] { "ServiceProviderId", "Authority", "ReasonCode" },
                unique: true,
                filter: "\"ServiceProviderId\" IS NOT NULL AND \"LiftedAt\" IS NULL AND \"Authority\" = 'System'");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeRestrictions_Active_ShortStayListingId",
                table: "AdministrativeRestrictions",
                columns: new[] { "ShortStayListingId", "Authority", "ReasonCode" },
                unique: true,
                filter: "\"ShortStayListingId\" IS NOT NULL AND \"LiftedAt\" IS NULL AND \"Authority\" = 'System'");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeRestrictions_ActiveHuman_AgencyId",
                table: "AdministrativeRestrictions",
                columns: new[] { "AgencyId", "Authority" },
                unique: true,
                filter: "\"AgencyId\" IS NOT NULL AND \"LiftedAt\" IS NULL AND \"Authority\" <> 'System'");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeRestrictions_ActiveHuman_PropertyId",
                table: "AdministrativeRestrictions",
                columns: new[] { "PropertyId", "Authority" },
                unique: true,
                filter: "\"PropertyId\" IS NOT NULL AND \"LiftedAt\" IS NULL AND \"Authority\" <> 'System'");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeRestrictions_ActiveHuman_ServiceProviderId",
                table: "AdministrativeRestrictions",
                columns: new[] { "ServiceProviderId", "Authority" },
                unique: true,
                filter: "\"ServiceProviderId\" IS NOT NULL AND \"LiftedAt\" IS NULL AND \"Authority\" <> 'System'");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeRestrictions_ActiveHuman_ShortStayListingId",
                table: "AdministrativeRestrictions",
                columns: new[] { "ShortStayListingId", "Authority" },
                unique: true,
                filter: "\"ShortStayListingId\" IS NOT NULL AND \"LiftedAt\" IS NULL AND \"Authority\" <> 'System'");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeRestrictions_ImposedByDecisionId",
                table: "AdministrativeRestrictions",
                column: "ImposedByDecisionId");

            migrationBuilder.CreateIndex(
                name: "IX_AdministrativeRestrictions_LiftedByDecisionId",
                table: "AdministrativeRestrictions",
                column: "LiftedByDecisionId");

            migrationBuilder.CreateIndex(
                name: "IX_ConflictOfInterestReferrals_AssignmentId",
                table: "ConflictOfInterestReferrals",
                column: "AssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_ConflictOfInterestReferrals_OpenPerPerson",
                table: "ConflictOfInterestReferrals",
                columns: new[] { "UserId", "ResourceType", "ResourceId" },
                unique: true,
                filter: "\"Status\" = 'Open'");

            migrationBuilder.CreateIndex(
                name: "IX_ConflictOfInterestReferrals_Queue",
                table: "ConflictOfInterestReferrals",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ConflictOfInterestReferrals_ResolvedDecisionId",
                table: "ConflictOfInterestReferrals",
                column: "ResolvedDecisionId");

            migrationBuilder.CreateIndex(
                name: "IX_JurisdictionChanges_AgencyId",
                table: "JurisdictionChanges",
                column: "AgencyId");

            migrationBuilder.CreateIndex(
                name: "IX_JurisdictionChanges_DecisionId",
                table: "JurisdictionChanges",
                column: "DecisionId");

            migrationBuilder.CreateIndex(
                name: "IX_JurisdictionChanges_FromGovernorateId",
                table: "JurisdictionChanges",
                column: "FromGovernorateId");

            migrationBuilder.CreateIndex(
                name: "IX_JurisdictionChanges_PropertyId",
                table: "JurisdictionChanges",
                column: "PropertyId");

            migrationBuilder.CreateIndex(
                name: "IX_JurisdictionChanges_ServiceProviderId",
                table: "JurisdictionChanges",
                column: "ServiceProviderId");

            migrationBuilder.CreateIndex(
                name: "IX_JurisdictionChanges_ShortStayListingId",
                table: "JurisdictionChanges",
                column: "ShortStayListingId");

            migrationBuilder.CreateIndex(
                name: "IX_JurisdictionChanges_ToGovernorateId",
                table: "JurisdictionChanges",
                column: "ToGovernorateId");

            migrationBuilder.CreateIndex(
                name: "IX_ModerationCases_OpenPer_AgencyId",
                table: "ModerationCases",
                column: "AgencyId",
                unique: true,
                filter: "\"AgencyId\" IS NOT NULL AND \"Status\" IN ('Open', 'InReview', 'Referred')");

            migrationBuilder.CreateIndex(
                name: "IX_ModerationCases_OpenPer_PropertyId",
                table: "ModerationCases",
                column: "PropertyId",
                unique: true,
                filter: "\"PropertyId\" IS NOT NULL AND \"Status\" IN ('Open', 'InReview', 'Referred')");

            migrationBuilder.CreateIndex(
                name: "IX_ModerationCases_OpenPer_ServiceProviderId",
                table: "ModerationCases",
                column: "ServiceProviderId",
                unique: true,
                filter: "\"ServiceProviderId\" IS NOT NULL AND \"Status\" IN ('Open', 'InReview', 'Referred')");

            migrationBuilder.CreateIndex(
                name: "IX_ModerationCases_OpenPer_ShortStayListingId",
                table: "ModerationCases",
                column: "ShortStayListingId",
                unique: true,
                filter: "\"ShortStayListingId\" IS NOT NULL AND \"Status\" IN ('Open', 'InReview', 'Referred')");

            migrationBuilder.CreateIndex(
                name: "IX_ModerationCases_Queue",
                table: "ModerationCases",
                columns: new[] { "Status", "RiskTier", "DueAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_ServiceProviderApplications_Governorates_HeadquartersGovern~",
                table: "ServiceProviderApplications",
                column: "HeadquartersGovernorateId",
                principalTable: "Governorates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ServiceProviders_Governorates_HeadquartersGovernorateId",
                table: "ServiceProviders",
                column: "HeadquartersGovernorateId",
                principalTable: "Governorates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ServiceProviderApplications_Governorates_HeadquartersGovern~",
                table: "ServiceProviderApplications");

            migrationBuilder.DropForeignKey(
                name: "FK_ServiceProviders_Governorates_HeadquartersGovernorateId",
                table: "ServiceProviders");

            migrationBuilder.DropTable(
                name: "AdministrativeDecisionReasons");

            migrationBuilder.DropTable(
                name: "AdministrativeRestrictions");

            migrationBuilder.DropTable(
                name: "ConflictOfInterestReferrals");

            migrationBuilder.DropTable(
                name: "JurisdictionChanges");

            migrationBuilder.DropTable(
                name: "AdministrativeDecisions");

            migrationBuilder.DropTable(
                name: "AdministrativeAssignments");

            migrationBuilder.DropTable(
                name: "ModerationCases");

            migrationBuilder.DropIndex(
                name: "IX_ServiceProviders_HeadquartersGovernorateId",
                table: "ServiceProviders");

            migrationBuilder.DropIndex(
                name: "IX_ServiceProviderApplications_HeadquartersGovernorateId",
                table: "ServiceProviderApplications");

            migrationBuilder.DropIndex(
                name: "IX_Agencies_Governorate_Approval",
                table: "Agencies");

            migrationBuilder.DropColumn(
                name: "HeadquartersGovernorateId",
                table: "ServiceProviders");

            migrationBuilder.DropColumn(
                name: "HeadquartersGovernorateId",
                table: "ServiceProviderApplications");

            migrationBuilder.DropColumn(
                name: "ApprovalDecidedAt",
                table: "Agencies");

            migrationBuilder.DropColumn(
                name: "ApprovalStatus",
                table: "Agencies");

            migrationBuilder.DropSequence(
                name: "AdministrativeDecisionNumberSeq");
        }
    }
}
