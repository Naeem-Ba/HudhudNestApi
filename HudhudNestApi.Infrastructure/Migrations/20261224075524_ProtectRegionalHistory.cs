using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <summary>
    /// Regional administration P1, second step, manual SQL only. It makes the decision and jurisdiction history
    /// append-only in the database, and gives every take-down and provider suspension that exists today its own
    /// restriction row. No existing row is changed.
    /// </summary>
    public partial class ProtectRegionalHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The application has no update or delete path for these rows; the database refuses one too. TRUNCATE (test
            // cleanup, restore) is not a row operation and is not blocked.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION "RegionalHistory_AppendOnly"() RETURNS trigger AS $$
                BEGIN
                    RAISE EXCEPTION '% is append-only: % is not allowed', TG_TABLE_NAME, TG_OP
                        USING ERRCODE = 'restrict_violation';
                END;
                $$ LANGUAGE plpgsql;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER "TR_AdministrativeDecisions_AppendOnly"
                BEFORE UPDATE OR DELETE ON "AdministrativeDecisions"
                FOR EACH ROW EXECUTE FUNCTION "RegionalHistory_AppendOnly"();
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER "TR_JurisdictionChanges_AppendOnly"
                BEFORE UPDATE OR DELETE ON "JurisdictionChanges"
                FOR EACH ROW EXECUTE FUNCTION "RegionalHistory_AppendOnly"();
                """);

            // The free text of a reason may have to be erased for privacy. It can be blanked with a date, never reworded.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION "AdministrativeDecisionReasons_RedactOnly"() RETURNS trigger AS $$
                BEGIN
                    IF TG_OP = 'UPDATE' AND NEW."DecisionId" = OLD."DecisionId"
                       AND NEW."ReasonText" IS NULL AND NEW."RedactedAt" IS NOT NULL THEN
                        RETURN NEW;
                    END IF;
                    RAISE EXCEPTION 'AdministrativeDecisionReasons can only be redacted: % is not allowed', TG_OP
                        USING ERRCODE = 'restrict_violation';
                END;
                $$ LANGUAGE plpgsql;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER "TR_AdministrativeDecisionReasons_RedactOnly"
                BEFORE UPDATE OR DELETE ON "AdministrativeDecisionReasons"
                FOR EACH ROW EXECUTE FUNCTION "AdministrativeDecisionReasons_RedactOnly"();
                """);

            // WasPublishedBefore stays NULL: nobody recorded it. A NULL is restored the way such listings always were.
            migrationBuilder.Sql(LegacyListings("Properties", "PropertyId"));
            migrationBuilder.Sql(LegacyListings("ShortStayListings", "ShortStayListingId"));
            migrationBuilder.Sql("""
                INSERT INTO "AdministrativeRestrictions"
                    ("Id", "ServiceProviderId", "Kind", "Authority", "ReasonCode", "IsLegacy", "ImposedAt")
                SELECT gen_random_uuid(), p."Id", 'Suspended', 'Central', 'LEGACY_TAKE_DOWN', TRUE, p."UpdatedAt"
                FROM "ServiceProviders" p
                WHERE p."Status" = 'Suspended'
                  AND NOT EXISTS (SELECT 1 FROM "AdministrativeRestrictions" r
                                  WHERE r."ServiceProviderId" = p."Id" AND r."LiftedAt" IS NULL);
                """);
        }

        private static string LegacyListings(string table, string column) => $"""
            INSERT INTO "AdministrativeRestrictions"
                ("Id", "{column}", "Kind", "Authority", "ReasonCode", "IsLegacy", "ImposedAt")
            SELECT gen_random_uuid(), l."Id", 'Hidden',
                   CASE WHEN l."TakenDownReason" IN ('ACCOUNT_DISABLED', '{PlanEndedText}') THEN 'System' ELSE 'Central' END,
                   CASE l."TakenDownReason" WHEN 'ACCOUNT_DISABLED' THEN 'ACCOUNT_DISABLED'
                                            WHEN '{PlanEndedText}' THEN 'AGENCY_PLAN_EXPIRED'
                                            ELSE 'LEGACY_TAKE_DOWN' END,
                   TRUE, l."TakenDownAt"
            FROM "{table}" l
            WHERE l."TakenDownAt" IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM "AdministrativeRestrictions" r
                              WHERE r."{column}" = l."Id" AND r."LiftedAt" IS NULL);
            """;

        /// <summary>The text the plan sweep has written since 2026-11-07, frozen here on purpose.</summary>
        private const string PlanEndedText =
            "انتهت الخطة المدفوعة لمالك المكتب وانقضت مهلة التجديد؛ تعود الإعلانات للظهور فور تجديد الخطة.";

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "TR_AdministrativeDecisionReasons_RedactOnly" ON "AdministrativeDecisionReasons";
                DROP FUNCTION IF EXISTS "AdministrativeDecisionReasons_RedactOnly"();
                DROP TRIGGER IF EXISTS "TR_JurisdictionChanges_AppendOnly" ON "JurisdictionChanges";
                DROP TRIGGER IF EXISTS "TR_AdministrativeDecisions_AppendOnly" ON "AdministrativeDecisions";
                DROP FUNCTION IF EXISTS "RegionalHistory_AppendOnly"();
                """);
        }
    }
}
