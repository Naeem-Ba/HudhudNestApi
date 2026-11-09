using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLocationCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LocationId",
                table: "Properties",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LocationImportBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Source = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    License = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RowsTotal = table.Column<int>(type: "integer", nullable: false),
                    RowsStaged = table.Column<int>(type: "integer", nullable: false),
                    RowsSkipped = table.Column<int>(type: "integer", nullable: false),
                    ErrorsJson = table.Column<string>(type: "jsonb", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CommittedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocationImportBatches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LocationPolicySettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    StreetAutoApprovalEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    StreetAutoApprovalMinScore = table.Column<decimal>(type: "numeric(4,3)", precision: 4, scale: 3, nullable: false),
                    MaxAutoApprovalsPerUserPerDay = table.Column<int>(type: "integer", nullable: false),
                    FuzzyDuplicateThreshold = table.Column<decimal>(type: "numeric(4,3)", precision: 4, scale: 3, nullable: false),
                    ExternalLookupEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocationPolicySettings", x => x.Id);
                    table.CheckConstraint("CK_LocationPolicySettings_Fuzzy", "\"FuzzyDuplicateThreshold\" BETWEEN 0 AND 1");
                    table.CheckConstraint("CK_LocationPolicySettings_PerUser", "\"MaxAutoApprovalsPerUserPerDay\" BETWEEN 0 AND 1000");
                    table.CheckConstraint("CK_LocationPolicySettings_Score", "\"StreetAutoApprovalMinScore\" BETWEEN 0 AND 1");
                    table.CheckConstraint("CK_LocationPolicySettings_SingleRow", "\"Id\" = 1");
                });

            migrationBuilder.CreateTable(
                name: "Locations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CountryCode = table.Column<string>(type: "character(2)", fixedLength: true, maxLength: 2, nullable: false),
                    Type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ParentLocationId = table.Column<int>(type: "integer", nullable: true),
                    Path = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    Depth = table.Column<int>(type: "integer", nullable: false),
                    OfficialName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    NameAr = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    NameEn = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    NameDe = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    NormalizedKey = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    SearchText = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Latitude = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: true),
                    Longitude = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: true),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ExternalProvider = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ExternalPlaceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SourceLicense = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    VerificationStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ApprovalStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ConfidenceScore = table.Column<decimal>(type: "numeric(4,3)", precision: 4, scale: 3, nullable: true),
                    AutoApproved = table.Column<bool>(type: "boolean", nullable: false),
                    ApprovalReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    IsArchived = table.Column<bool>(type: "boolean", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    MergedIntoLocationId = table.Column<int>(type: "integer", nullable: true),
                    ImportBatchId = table.Column<Guid>(type: "uuid", nullable: true),
                    LegacyGovernorateId = table.Column<int>(type: "integer", nullable: true),
                    LegacyDistrictId = table.Column<int>(type: "integer", nullable: true),
                    LegacyNeighborhoodId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Locations", x => x.Id);
                    table.CheckConstraint("CK_Locations_ConfidenceScore", "\"ConfidenceScore\" IS NULL OR \"ConfidenceScore\" BETWEEN 0 AND 1");
                    table.CheckConstraint("CK_Locations_CountryHasNoParent", "(\"Type\" = 'Country') = (\"ParentLocationId\" IS NULL)");
                    table.CheckConstraint("CK_Locations_Latitude", "\"Latitude\" IS NULL OR \"Latitude\" BETWEEN -90 AND 90");
                    table.CheckConstraint("CK_Locations_Longitude", "\"Longitude\" IS NULL OR \"Longitude\" BETWEEN -180 AND 180");
                    table.CheckConstraint("CK_Locations_NotOwnParent", "\"ParentLocationId\" IS NULL OR \"ParentLocationId\" <> \"Id\"");
                    table.ForeignKey(
                        name: "FK_Locations_Districts_LegacyDistrictId",
                        column: x => x.LegacyDistrictId,
                        principalTable: "Districts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Locations_Governorates_LegacyGovernorateId",
                        column: x => x.LegacyGovernorateId,
                        principalTable: "Governorates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Locations_LocationImportBatches_ImportBatchId",
                        column: x => x.ImportBatchId,
                        principalTable: "LocationImportBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Locations_Locations_MergedIntoLocationId",
                        column: x => x.MergedIntoLocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Locations_Locations_ParentLocationId",
                        column: x => x.ParentLocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Locations_Neighborhoods_LegacyNeighborhoodId",
                        column: x => x.LegacyNeighborhoodId,
                        principalTable: "Neighborhoods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LocationAliases",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    LocationId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    Language = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: true),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocationAliases", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LocationAliases_Locations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LocationChanges",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    LocationId = table.Column<int>(type: "integer", nullable: false),
                    Action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    BeforeJson = table.Column<string>(type: "jsonb", nullable: true),
                    AfterJson = table.Column<string>(type: "jsonb", nullable: true),
                    At = table.Column<DateTime>(type: "timestamp without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocationChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LocationChanges_Locations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LocationRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ParentLocationId = table.Column<int>(type: "integer", nullable: false),
                    ProposedName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ProposedNameAr = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ProposedNameEn = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ProposedNameDe = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Latitude = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: true),
                    Longitude = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: true),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ExternalProvider = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ExternalPlaceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SubmittedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    PropertyId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ConfidenceScore = table.Column<decimal>(type: "numeric(4,3)", precision: 4, scale: 3, nullable: true),
                    AutoApproved = table.Column<bool>(type: "boolean", nullable: false),
                    DecisionCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    DecisionReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ValidationJson = table.Column<string>(type: "jsonb", nullable: true),
                    DuplicateOfLocationId = table.Column<int>(type: "integer", nullable: true),
                    ResultingLocationId = table.Column<int>(type: "integer", nullable: true),
                    ReviewedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ReviewNotes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocationRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LocationRequests_Locations_DuplicateOfLocationId",
                        column: x => x.DuplicateOfLocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_LocationRequests_Locations_ParentLocationId",
                        column: x => x.ParentLocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LocationRequests_Locations_ResultingLocationId",
                        column: x => x.ResultingLocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_LocationRequests_Properties_PropertyId",
                        column: x => x.PropertyId,
                        principalTable: "Properties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_LocationRequests_UserAccounts_SubmittedByUserId",
                        column: x => x.SubmittedByUserId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "LocationPolicySettings",
                columns: new[] { "Id", "ExternalLookupEnabled", "FuzzyDuplicateThreshold", "MaxAutoApprovalsPerUserPerDay", "StreetAutoApprovalEnabled", "StreetAutoApprovalMinScore", "UpdatedAt", "UpdatedBy" },
                values: new object[] { 1, true, 0.85m, 10, true, 0.75m, new DateTime(2026, 11, 9, 0, 0, 0, 0, DateTimeKind.Utc), null });

            migrationBuilder.CreateIndex(
                name: "IX_Properties_LocationId",
                table: "Properties",
                column: "LocationId",
                filter: "\"LocationId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LocationAliases_LocationId_NormalizedName",
                table: "LocationAliases",
                columns: new[] { "LocationId", "NormalizedName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LocationAliases_NormalizedName",
                table: "LocationAliases",
                column: "NormalizedName");

            migrationBuilder.CreateIndex(
                name: "IX_LocationChanges_At",
                table: "LocationChanges",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_LocationChanges_LocationId_At",
                table: "LocationChanges",
                columns: new[] { "LocationId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationImportBatches_CreatedAt",
                table: "LocationImportBatches",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_LocationRequests_DuplicateOfLocationId",
                table: "LocationRequests",
                column: "DuplicateOfLocationId");

            migrationBuilder.CreateIndex(
                name: "IX_LocationRequests_ParentLocationId_Type_Status",
                table: "LocationRequests",
                columns: new[] { "ParentLocationId", "Type", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationRequests_PropertyId",
                table: "LocationRequests",
                column: "PropertyId");

            migrationBuilder.CreateIndex(
                name: "IX_LocationRequests_ResultingLocationId",
                table: "LocationRequests",
                column: "ResultingLocationId");

            migrationBuilder.CreateIndex(
                name: "IX_LocationRequests_Status_CreatedAt",
                table: "LocationRequests",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_LocationRequests_SubmittedByUserId_CreatedAt",
                table: "LocationRequests",
                columns: new[] { "SubmittedByUserId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Locations_ApprovalStatus",
                table: "Locations",
                column: "ApprovalStatus");

            migrationBuilder.CreateIndex(
                name: "IX_Locations_CountryCode_Type",
                table: "Locations",
                columns: new[] { "CountryCode", "Type" });

            migrationBuilder.CreateIndex(
                name: "IX_Locations_ImportBatchId",
                table: "Locations",
                column: "ImportBatchId",
                filter: "\"ImportBatchId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Locations_LegacyDistrictId",
                table: "Locations",
                column: "LegacyDistrictId",
                unique: true,
                filter: "\"LegacyDistrictId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Locations_LegacyGovernorateId",
                table: "Locations",
                column: "LegacyGovernorateId",
                unique: true,
                filter: "\"LegacyGovernorateId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Locations_LegacyNeighborhoodId",
                table: "Locations",
                column: "LegacyNeighborhoodId",
                unique: true,
                filter: "\"LegacyNeighborhoodId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Locations_MergedIntoLocationId",
                table: "Locations",
                column: "MergedIntoLocationId",
                filter: "\"MergedIntoLocationId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Locations_ParentLocationId_Type_SortOrder",
                table: "Locations",
                columns: new[] { "ParentLocationId", "Type", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_Locations_Path",
                table: "Locations",
                column: "Path")
                .Annotation("Npgsql:IndexOperators", new[] { "text_pattern_ops" });

            migrationBuilder.CreateIndex(
                name: "UX_Locations_External",
                table: "Locations",
                columns: new[] { "ExternalProvider", "ExternalPlaceId" },
                unique: true,
                filter: "\"ExternalPlaceId\" IS NOT NULL AND NOT \"IsArchived\"");

            migrationBuilder.CreateIndex(
                name: "UX_Locations_Parent_Type_Key",
                table: "Locations",
                columns: new[] { "ParentLocationId", "Type", "NormalizedKey" },
                unique: true,
                filter: "NOT \"IsArchived\" AND \"ApprovalStatus\" <> 'Rejected'");

            migrationBuilder.AddForeignKey(
                name: "FK_Properties_Locations_LocationId",
                table: "Properties",
                column: "LocationId",
                principalTable: "Locations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Trigram search over every name of a place (autocomplete is substring search).
            migrationBuilder.Sql("""
                CREATE INDEX IF NOT EXISTS "IX_Locations_SearchText_Trgm"
                ON "Locations" USING GIN ("SearchText" gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS "IX_LocationAliases_NormalizedName_Trgm"
                ON "LocationAliases" USING GIN ("NormalizedName" gin_trgm_ops);
                """);

            // The hierarchy rule enforced by the database as well: a child ranks strictly below its parent, so a
            // cycle (a place under its own descendant) cannot be stored whatever code writes the row.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION locations_level_rank(level text) RETURNS integer
                LANGUAGE sql IMMUTABLE AS $$
                    SELECT CASE level
                        WHEN 'Country' THEN 10 WHEN 'Governorate' THEN 20 WHEN 'City' THEN 30
                        WHEN 'District' THEN 40 WHEN 'Neighborhood' THEN 50 WHEN 'Street' THEN 60 END
                $$;

                CREATE OR REPLACE FUNCTION locations_enforce_parent_rank() RETURNS trigger
                LANGUAGE plpgsql AS $$
                DECLARE parent_type text;
                BEGIN
                    IF NEW."ParentLocationId" IS NULL THEN RETURN NEW; END IF;
                    SELECT "Type" INTO parent_type FROM "Locations" WHERE "Id" = NEW."ParentLocationId";
                    IF parent_type IS NULL THEN
                        RAISE EXCEPTION 'Parent location % does not exist', NEW."ParentLocationId" USING ERRCODE = '23503';
                    END IF;
                    IF locations_level_rank(NEW."Type") <= locations_level_rank(parent_type) THEN
                        RAISE EXCEPTION 'A % cannot be placed under a %', NEW."Type", parent_type USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $$;

                DROP TRIGGER IF EXISTS trg_locations_parent_rank ON "Locations";
                CREATE TRIGGER trg_locations_parent_rank
                BEFORE INSERT OR UPDATE OF "ParentLocationId", "Type" ON "Locations"
                FOR EACH ROW EXECUTE FUNCTION locations_enforce_parent_rank();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_locations_parent_rank ON "Locations";
                DROP FUNCTION IF EXISTS locations_enforce_parent_rank();
                DROP FUNCTION IF EXISTS locations_level_rank(text);
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_Properties_Locations_LocationId",
                table: "Properties");

            migrationBuilder.DropTable(
                name: "LocationAliases");

            migrationBuilder.DropTable(
                name: "LocationChanges");

            migrationBuilder.DropTable(
                name: "LocationPolicySettings");

            migrationBuilder.DropTable(
                name: "LocationRequests");

            migrationBuilder.DropTable(
                name: "Locations");

            migrationBuilder.DropTable(
                name: "LocationImportBatches");

            migrationBuilder.DropIndex(
                name: "IX_Properties_LocationId",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "LocationId",
                table: "Properties");
        }
    }
}
