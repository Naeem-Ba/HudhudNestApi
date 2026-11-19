-- HudhudNest database audit, Phase 2: read-only integrity, workload and growth checks for production.
--
-- Read only: one READ ONLY transaction ending in ROLLBACK, statement_timeout 30 s, counts and catalog data only.
-- pg_stat_statements text is normalised by PostgreSQL (literal values replaced by $1, $2 ...), so it carries no
-- user data.
--
-- The Supabase SQL editor shows only the LAST result grid of a run. Run each block (Q201 ... Q214) on its own,
-- or select one block and press Run, and send every grid back.

BEGIN TRANSACTION READ ONLY;
SET LOCAL statement_timeout = '30s';

-- Q201 the 25 statements that cost the most database time since stats were last reset
SELECT left(regexp_replace(query, '\s+', ' ', 'g'), 220) AS query,
       calls,
       round(total_exec_time::numeric, 1)          AS total_ms,
       round(mean_exec_time::numeric, 2)           AS mean_ms,
       round(max_exec_time::numeric, 1)            AS max_ms,
       rows,
       shared_blks_hit + shared_blks_read          AS blocks,
       temp_blks_written
FROM pg_stat_statements
WHERE dbid = (SELECT oid FROM pg_database WHERE datname = current_database())
ORDER BY total_exec_time DESC
LIMIT 25;

-- Q202 the 15 slowest statements on average (called at least 5 times)
SELECT left(regexp_replace(query, '\s+', ' ', 'g'), 220) AS query,
       calls, round(mean_exec_time::numeric, 2) AS mean_ms, round(max_exec_time::numeric, 1) AS max_ms
FROM pg_stat_statements
WHERE dbid = (SELECT oid FROM pg_database WHERE datname = current_database()) AND calls >= 5
ORDER BY mean_exec_time DESC
LIMIT 15;

-- Q203 sequential vs index scans per table, and dead rows (bloat / vacuum health)
SELECT relname, seq_scan, seq_tup_read, idx_scan, n_live_tup, n_dead_tup,
       last_autovacuum, last_autoanalyze
FROM pg_stat_user_tables
WHERE schemaname = 'public'
ORDER BY seq_tup_read DESC
LIMIT 25;

-- Q204 connections right now (who and in what state; no query text)
SELECT usename, application_name, state, count(*) AS connections,
       max(now() - xact_start) AS longest_open_transaction
FROM pg_stat_activity
WHERE datname = current_database()
GROUP BY 1, 2, 3
ORDER BY 4 DESC;

-- Q205 growth per day of the tables that grow without users (last 30 days)
SELECT 'DistributionRuns' AS table_name, date_trunc('day', "CreatedAt")::date AS day, count(*)
FROM "DistributionRuns" WHERE "CreatedAt" > now() - interval '30 days' GROUP BY 2
UNION ALL
SELECT 'AuditLogs', date_trunc('day', "Timestamp")::date, count(*)
FROM "AuditLogs" WHERE "Timestamp" > now() - interval '30 days' GROUP BY 2
UNION ALL
SELECT 'RefreshTokens', date_trunc('day', "CreatedAt")::date, count(*)
FROM "RefreshTokens" WHERE "CreatedAt" > now() - interval '30 days' GROUP BY 2
ORDER BY 1, 2;

-- Q206 what DistributionRuns records (status / trigger / reason mix)
SELECT "TriggerType", "Status", left(coalesce("ResultReason", ''), 60) AS reason, count(*),
       min("CreatedAt") AS first_seen, max("CreatedAt") AS last_seen
FROM "DistributionRuns"
GROUP BY 1, 2, 3
ORDER BY 4 DESC
LIMIT 20;

-- Q207 plan state: UserAccounts read model vs the payment system (DB-08)
SELECT
  (SELECT count(*) FROM "UserAccounts" WHERE "PlanId" IS NOT NULL)                                   AS accounts_with_plan,
  (SELECT count(*) FROM "UserAccounts" WHERE "PlanExpiresAt" IS NOT NULL AND "PlanExpiresAt" < now()
          AND "PlanStatus" = 'Active')                                                               AS active_but_expired,
  (SELECT count(*) FROM "PaymentSubscriptions" s JOIN "UserAccounts" a ON a."Id" = s."UserId"
          WHERE s."Status" IN ('Active', 'PastDue') AND a."PlanId" IS DISTINCT FROM s."PlanId")      AS subscription_plan_mismatch,
  (SELECT count(*) FROM "PaymentEntitlements" e JOIN "UserAccounts" a ON a."Id" = e."UserId"
          WHERE e."Status" = 'Active' AND e."PlanId" IS NOT NULL AND a."PlanId" IS DISTINCT FROM e."PlanId") AS entitlement_plan_mismatch;

-- Q208 status values actually stored (enum names, no personal data)
SELECT 'Properties.Status' AS col, "Status"::text AS value, count(*) FROM "Properties" GROUP BY 2
UNION ALL SELECT 'Properties.ListingType', "ListingType"::text, count(*) FROM "Properties" GROUP BY 2
UNION ALL SELECT 'UserAccounts.PlanStatus', coalesce("PlanStatus"::text, '<null>'), count(*) FROM "UserAccounts" GROUP BY 2
UNION ALL SELECT 'VisitRequests.Status', "Status"::text, count(*) FROM "VisitRequests" GROUP BY 2
UNION ALL SELECT 'Transactions.Status', "Status"::text, count(*) FROM "Transactions" GROUP BY 2
ORDER BY 1, 2;

-- Q209 money and range sanity on columns without a CHECK constraint (DB-07)
SELECT
  (SELECT count(*) FROM "ShortStayRoomTypes" WHERE "BasePricePerNight" < 0)             AS negative_room_price,
  (SELECT count(*) FROM "ShortStayPricingRules" WHERE "PricePerNight" < 0)              AS negative_rule_price,
  (SELECT count(*) FROM "ShortStayListings" WHERE "CleaningFee" < 0 OR "ExtraGuestFee" < 0 OR "ExtraBedFee" < 0
          OR "DepositPercentage" < 0 OR "DepositPercentage" > 100)                     AS bad_short_stay_fees,
  (SELECT count(*) FROM "ServiceRequests" WHERE "QuotedPrice" < 0 OR "FinalPrice" < 0)  AS negative_service_price,
  (SELECT count(*) FROM "Offers" WHERE "DiscountValue" < 0)                             AS negative_discount,
  (SELECT count(*) FROM "ValuationOfficeResponses" WHERE "EstimatedPrice" <= 0)         AS non_positive_estimate,
  (SELECT count(*) FROM "Properties" WHERE "Floor" < -5 OR "Floor" > 200)               AS floor_out_of_range,
  (SELECT count(*) FROM "Properties" p WHERE NOT EXISTS (SELECT 1 FROM "Currencies" c WHERE c."Code" = p."CurrencyCode")) AS unknown_currency_code;

-- Q210 soft-delete consistency across the main tables (IsDeleted and DeletedAt must agree)
SELECT 'Properties' AS t, count(*) FILTER (WHERE "IsDeleted" AND "DeletedAt" IS NULL) AS deleted_no_date,
       count(*) FILTER (WHERE NOT "IsDeleted" AND "DeletedAt" IS NOT NULL) AS date_not_deleted FROM "Properties"
UNION ALL SELECT 'Users', count(*) FILTER (WHERE "IsDeleted" AND "DeletedAt" IS NULL), count(*) FILTER (WHERE NOT "IsDeleted" AND "DeletedAt" IS NOT NULL) FROM "Users"
UNION ALL SELECT 'Messages', count(*) FILTER (WHERE "IsDeleted" AND "DeletedAt" IS NULL), count(*) FILTER (WHERE NOT "IsDeleted" AND "DeletedAt" IS NOT NULL) FROM "Messages"
UNION ALL SELECT 'Notifications', count(*) FILTER (WHERE "IsDeleted" AND "DeletedAt" IS NULL), count(*) FILTER (WHERE NOT "IsDeleted" AND "DeletedAt" IS NOT NULL) FROM "Notifications"
UNION ALL SELECT 'Agencies', count(*) FILTER (WHERE "IsDeleted" AND "DeletedAt" IS NULL), count(*) FILTER (WHERE NOT "IsDeleted" AND "DeletedAt" IS NOT NULL) FROM "Agencies";

-- Q211 location consistency: listings whose catalog place disagrees with the legacy governorate (DB-06)
SELECT
  (SELECT count(*) FROM "Properties" WHERE "GovernorateId" IS NOT NULL AND "LocationId" IS NULL)          AS legacy_without_catalog,
  (SELECT count(*) FROM "Properties" p JOIN "Locations" l ON l."Id" = p."LocationId"
          WHERE p."GovernorateId" IS NOT NULL
            AND NOT EXISTS (SELECT 1 FROM "Locations" a
                            WHERE a."LegacyGovernorateId" = p."GovernorateId"
                              AND (a."Id" = l."Id" OR l."Path" LIKE a."Path" || '%')))               AS catalog_outside_governorate,
  (SELECT count(*) FROM "Governorates" g WHERE NOT EXISTS (SELECT 1 FROM "Locations" l WHERE l."LegacyGovernorateId" = g."Id")) AS governorates_missing_in_catalog,
  (SELECT count(*) FROM "Districts" d WHERE NOT EXISTS (SELECT 1 FROM "Locations" l WHERE l."LegacyDistrictId" = d."Id"))       AS districts_missing_in_catalog;

-- Q212 settings that shape performance
SELECT name, setting, unit FROM pg_settings
WHERE name IN ('max_connections', 'shared_buffers', 'work_mem', 'effective_cache_size', 'random_page_cost',
               'statement_timeout', 'idle_in_transaction_session_timeout', 'autovacuum', 'default_statistics_target');

-- Q213 deadlocks, rollbacks and temp files since the database stats were last reset
SELECT xact_commit, xact_rollback, deadlocks, conflicts, temp_files, pg_size_pretty(temp_bytes) AS temp_bytes,
       blks_hit, blks_read,
       round(100.0 * blks_hit / nullif(blks_hit + blks_read, 0), 2) AS cache_hit_pct, stats_reset
FROM pg_stat_database WHERE datname = current_database();

-- Q214 DistributionRuns per listing (DB-17): how many runs each listing has, and whether any created a publication
SELECT count(DISTINCT "PropertyId")                                   AS listings_with_runs,
       max(c)                                                         AS most_runs_for_one_listing,
       round(avg(c), 1)                                               AS avg_runs_per_listing,
       (SELECT count(*) FROM "DistributionRuns" WHERE "PublicationsCreatedCount" > 0) AS runs_that_published,
       (SELECT count(*) FROM "SocialAccounts")                        AS social_accounts
FROM (SELECT "PropertyId", count(*) AS c FROM "DistributionRuns" GROUP BY 1) x;

ROLLBACK;
