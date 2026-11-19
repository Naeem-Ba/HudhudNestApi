-- HudhudNest database audit, Phase 1: read-only production discovery.
--
-- WHAT IT DOES: reads the catalog and counts rows. It writes nothing, creates nothing,
-- and returns no personal data (only counts, sizes and object names).
-- The whole script runs inside a READ ONLY transaction that ends with ROLLBACK, so even a
-- mistaken write would be refused by PostgreSQL.
--
-- HOW TO RUN (Supabase dashboard > SQL Editor, production project, quiet time):
--   paste the whole file, Run, then export/copy every result grid back to the audit thread.
-- Expected cost: catalog reads plus a few COUNT(*) on small tables; well under a minute today.
-- Each statement is capped at 30 s by statement_timeout.
--
-- Only columns that exist on the production schema as of the last known migration
-- (20261018055901_AddShortStayListingTakeDown) are referenced, so the script does not depend
-- on any of the ~35 migrations that are merged but not yet applied.

BEGIN TRANSACTION READ ONLY;
SET LOCAL statement_timeout = '30s';
SET LOCAL lock_timeout = '2s';

-- Q01 server, database size, connection role
SELECT version()                                        AS server_version,
       current_database()                               AS database,
       pg_size_pretty(pg_database_size(current_database())) AS database_size,
       current_user                                     AS connected_role,
       (SELECT rolsuper FROM pg_roles WHERE rolname = current_user)     AS role_is_superuser,
       (SELECT rolbypassrls FROM pg_roles WHERE rolname = current_user) AS role_bypasses_rls,
       current_setting('ssl', true)                     AS server_ssl_setting;

-- Q02 extensions
SELECT extname, extversion FROM pg_extension ORDER BY 1;

-- Q03 migration history: how far production really is
SELECT count(*) AS applied_migrations,
       max("MigrationId") AS last_migration
FROM "__EFMigrationsHistory";

SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 5;

-- Q04 every public table: estimated rows and size (estimates come from the planner statistics)
SELECT c.relname                                    AS table_name,
       c.reltuples::bigint                          AS estimated_rows,
       pg_size_pretty(pg_relation_size(c.oid))      AS table_size,
       pg_size_pretty(pg_indexes_size(c.oid))       AS index_size,
       pg_size_pretty(pg_total_relation_size(c.oid)) AS total_size,
       c.relrowsecurity                             AS rls_enabled,
       pg_get_userbyid(c.relowner)                  AS owner
FROM pg_class c
JOIN pg_namespace n ON n.oid = c.relnamespace
WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p')
ORDER BY pg_total_relation_size(c.oid) DESC;

-- Q05 schema object counts (compare with the code schema in DATABASE_SCHEMA_MAP.md)
SELECT 'tables' AS kind, count(*) FROM pg_tables WHERE schemaname = 'public'
UNION ALL SELECT 'indexes', count(*) FROM pg_indexes WHERE schemaname = 'public'
UNION ALL SELECT 'foreign keys', count(*) FROM pg_constraint WHERE contype = 'f' AND connamespace = 'public'::regnamespace
UNION ALL SELECT 'check constraints', count(*) FROM pg_constraint WHERE contype = 'c' AND connamespace = 'public'::regnamespace
UNION ALL SELECT 'rls policies', count(*) FROM pg_policies WHERE schemaname = 'public'
UNION ALL SELECT 'tables without rls', count(*) FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r' AND NOT c.relrowsecurity;

-- Q06 constraints that are NOT VALID (rule exists but old rows were never checked)
SELECT conrelid::regclass AS table_name, conname, contype
FROM pg_constraint
WHERE connamespace = 'public'::regnamespace AND NOT convalidated;

-- Q07 non-system schemas and who can use them (Supabase exposes some to the Data API)
SELECT n.nspname AS schema_name, pg_get_userbyid(n.nspowner) AS owner,
       has_schema_privilege('anon', n.oid, 'USAGE')          AS anon_usage,
       has_schema_privilege('authenticated', n.oid, 'USAGE') AS authenticated_usage
FROM pg_namespace n
WHERE n.nspname NOT LIKE 'pg\_%' AND n.nspname <> 'information_schema'
ORDER BY 1;

-- Q08 table privileges held by the Supabase API roles on public tables (should be none or RLS-guarded)
SELECT grantee, privilege_type, count(*) AS tables
FROM information_schema.role_table_grants
WHERE table_schema = 'public' AND grantee IN ('anon', 'authenticated', 'service_role', 'PUBLIC')
GROUP BY 1, 2 ORDER BY 1, 2;

-- Q09 roles that can log in (names and flags only, no secrets)
SELECT rolname, rolsuper, rolcreaterole, rolcreatedb, rolbypassrls, rolreplication
FROM pg_roles
WHERE rolcanlogin
ORDER BY 1;

-- Q10 index usage since statistics were last reset (feeds Phase 2; zero scans = candidate, not proof)
SELECT s.relname AS table_name, s.indexrelname AS index_name, s.idx_scan,
       pg_size_pretty(pg_relation_size(s.indexrelid)) AS index_size
FROM pg_stat_user_indexes s
WHERE s.schemaname = 'public'
ORDER BY s.idx_scan ASC, pg_relation_size(s.indexrelid) DESC
LIMIT 80;

SELECT stats_reset FROM pg_stat_database WHERE datname = current_database();

-- Q11 data counts that drive the audit (counts only)
SELECT
  (SELECT count(*) FROM "Users")                                             AS users,
  (SELECT count(*) FROM "Users" WHERE "IsDeleted")                           AS users_soft_deleted,
  (SELECT count(*) FROM "UserAccounts")                                      AS user_accounts,
  (SELECT count(*) FROM "Properties")                                        AS properties,
  (SELECT count(*) FROM "Properties" WHERE "IsDeleted")                      AS properties_soft_deleted,
  (SELECT count(*) FROM "Properties" WHERE "IsPublished" AND NOT "IsDeleted") AS properties_published,
  (SELECT count(*) FROM "PropertyImages")                                    AS property_images,
  (SELECT count(*) FROM "Agencies")                                          AS agencies,
  (SELECT count(*) FROM "ShortStayListings")                                 AS short_stay_listings,
  (SELECT count(*) FROM "ShortStayBookings")                                 AS short_stay_bookings,
  (SELECT count(*) FROM "Messages")                                          AS messages,
  (SELECT count(*) FROM "Notifications")                                     AS notifications,
  (SELECT count(*) FROM "RefreshTokens")                                     AS refresh_tokens,
  (SELECT count(*) FROM "PhoneOtpChallenges")                                AS otp_challenges,
  (SELECT count(*) FROM "AuditLogs")                                         AS audit_logs,
  (SELECT count(*) FROM "Transactions")                                      AS transactions,
  (SELECT count(*) FROM "DataProtectionKeys")                                AS data_protection_keys;

-- Q12 identity consistency: Users and UserAccounts are meant to be 1:1
SELECT
  (SELECT count(*) FROM "Users" u WHERE NOT EXISTS (SELECT 1 FROM "UserAccounts" a WHERE a."Id" = u."Id")) AS users_without_account,
  (SELECT count(*) FROM "UserAccounts" a WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = a."Id")) AS accounts_without_user,
  (SELECT count(*) FROM "Users" u JOIN "UserAccounts" a ON a."Id" = u."Id" WHERE u."IsDeleted" <> a."IsDeleted") AS soft_delete_flag_mismatch;

-- Q13 duplicates that must not exist
SELECT
  (SELECT count(*) FROM (SELECT lower("Email") FROM "Users" WHERE "Email" IS NOT NULL GROUP BY 1 HAVING count(*) > 1) d) AS duplicate_emails_case_insensitive,
  (SELECT count(*) FROM (SELECT "PhoneNumberLookupHash" FROM "Users" WHERE "PhoneNumberLookupHash" IS NOT NULL GROUP BY 1 HAVING count(*) > 1) d) AS duplicate_phone_hashes,
  (SELECT count(*) FROM "Users" WHERE "PhoneNumberLookupHash" IS NULL AND "PhoneNumber" IS NOT NULL) AS phone_without_lookup_hash,
  (SELECT count(*) FROM (SELECT "OwnerId", lower("Title") FROM "Properties" WHERE NOT "IsDeleted" GROUP BY 1, 2 HAVING count(*) > 1) d) AS same_owner_same_title_live_listings,
  (SELECT count(*) FROM (SELECT lower("Name") FROM "Agencies" WHERE NOT "IsDeleted" GROUP BY 1 HAVING count(*) > 1) d) AS agencies_same_name;

-- Q14 personal data still stored in plaintext (count only; fixed in code by ProtectPhoneNumbersAtRest + backfill)
SELECT
  (SELECT count(*) FROM "Users" WHERE "NormalizedPhoneNumber" IS NOT NULL) AS users_with_plaintext_phone_column,
  (SELECT count(*) FROM "Users" WHERE "UserName" ~ '^\+?[0-9]{8,}$')       AS users_with_phone_shaped_username;

-- Q15 orphans in links that have no foreign key on the production schema yet
SELECT
  (SELECT count(*) FROM "ShortStayListings" l WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = l."OwnerId")) AS short_stay_owner_missing,
  (SELECT count(*) FROM "ShortStayBookings" b WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = b."GuestId")) AS booking_guest_missing,
  (SELECT count(*) FROM "ShortStayReviews" r WHERE NOT EXISTS (SELECT 1 FROM "ShortStayBookings" b WHERE b."Id" = r."BookingId")) AS review_booking_missing,
  (SELECT count(*) FROM "Transactions" t WHERE NOT EXISTS (SELECT 1 FROM "Currencies" c WHERE c."Id" = t."CurrencyId")) AS transaction_currency_missing,
  (SELECT count(*) FROM "Notifications" n WHERE n."PropertyId" IS NOT NULL AND NOT EXISTS (SELECT 1 FROM "Properties" p WHERE p."Id" = n."PropertyId")) AS notification_property_missing;

-- Q16 lifecycle and money sanity
SELECT
  (SELECT count(*) FROM "Properties" WHERE "IsDeleted" AND "DeletedAt" IS NULL)              AS deleted_without_deleted_at,
  (SELECT count(*) FROM "Properties" WHERE "IsPublished" AND NOT "IsDeleted" AND "ExpiresAt" IS NULL) AS published_without_expiry,
  (SELECT count(*) FROM "Properties" WHERE "ExpiresAt" < "CreatedAt")                       AS expires_before_created,
  (SELECT count(*) FROM "Properties" WHERE "PublishedAt" < "CreatedAt" - interval '1 minute') AS published_before_created,
  (SELECT count(*) FROM "Properties" WHERE coalesce("Deposit", 0) < 0 OR coalesce("AdditionalCosts", 0) < 0) AS negative_deposit_or_costs,
  (SELECT count(*) FROM "Transactions" WHERE "Amount" <= 0)                                  AS non_positive_transactions,
  (SELECT count(*) FROM "ShortStayBookings" WHERE "CheckOut" <= "CheckIn")                   AS booking_checkout_not_after_checkin,
  (SELECT count(*) FROM "ShortStayBookings" WHERE "RemainingAmount" <> "TotalAmount" - "DepositAmount") AS booking_remaining_drift;

-- Q17 columns the code never reads or writes: are they really empty in production?
SELECT
  count(*) FILTER (WHERE "ViewsCount" <> 0)          AS views_count_nonzero,
  count(*) FILTER (WHERE "FavoritesCount" <> 0)      AS favorites_count_nonzero,
  count(*) FILTER (WHERE "YearBuilt" IS NOT NULL)    AS year_built_set,
  count(*) FILTER (WHERE "AgentId" IS NOT NULL)      AS agent_id_set,
  count(*) FILTER (WHERE "HasElectricity" OR "HasWater" OR "HasGas" OR "HasInternet" OR "HasAC"
                   OR "HasGenerator" OR "HasSolarPanels" OR "HasView" OR "HasLegalDispute") AS any_utility_flag_set,
  count(*) FILTER (WHERE "ElectricityHoursPerDay" IS NOT NULL OR "WaterDaysPerWeek" IS NOT NULL
                   OR "WaterSource" IS NOT NULL OR "InternetType" IS NOT NULL) AS any_utility_detail_set,
  count(*) FILTER (WHERE "KitchenCount" IS NOT NULL OR "LivingRoomsCount" IS NOT NULL OR "ParkingCount" IS NOT NULL) AS any_room_count_set,
  count(*) FILTER (WHERE "ZoningStatus" <> 'Unknown' OR "ZoningNotes" IS NOT NULL OR "LegalStatusNotes" IS NOT NULL
                   OR "LegalDisputeNotes" IS NOT NULL OR "ViewDescription" IS NOT NULL) AS any_legal_or_view_note_set,
  count(*) FILTER (WHERE "BuildingNumber" IS NOT NULL OR "GoogleMapsUrl" IS NOT NULL) AS building_or_maps_set
FROM "Properties";

-- Q18 HostVerificationRecords: the code has no reader or writer
SELECT count(*) AS host_verification_rows FROM "HostVerificationRecords";

ROLLBACK;

-- Follow-up (2026-11-19): which public objects can the Supabase API roles touch, and which table has no RLS?
-- BEGIN TRANSACTION READ ONLY;
-- SELECT table_name, string_agg(DISTINCT grantee, ', ') AS roles
-- FROM information_schema.role_table_grants
-- WHERE table_schema = 'public' AND grantee IN ('anon', 'authenticated')
-- GROUP BY table_name;
-- SELECT relname FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relkind = 'r' AND NOT relrowsecurity;
-- ROLLBACK;
