EXPLAIN (ANALYZE, BUFFERS, VERBOSE, SETTINGS, FORMAT JSON)
-- Mirrors PropertyGeoSearchRepository (R-04): every spatial operation is on the PUBLIC point, "PublicGeoLocation".
-- The ordered GiST scan reads a window (pageSize + offset + 64 = 84 here); the distance of the last row that belongs on the
-- page is the cut-off, and every candidate up to it (ties included) is ordered by (distance, newest, id), so paging is stable.
WITH cand AS MATERIALIZED (
    SELECT p.*,
           ST_Distance(
               p."PublicGeoLocation",
               ST_SetSRID(ST_MakePoint(36.2765, 33.5138), 4326)::geography) AS "CandDistance"
    FROM "Properties" p
    WHERE NOT p."IsDeleted"
      AND p."IsPublished"
      AND (p."ExpiresAt" IS NULL OR p."ExpiresAt" > now())
      AND p."PublicGeoLocation" IS NOT NULL
    ORDER BY p."PublicGeoLocation" <->
             ST_SetSRID(ST_MakePoint(36.2765, 33.5138), 4326)::geography
    LIMIT 84
),
cut AS (
    SELECT "CandDistance" AS cutoff FROM cand ORDER BY "CandDistance" OFFSET 19 LIMIT 1
),
nearest AS (
    SELECT c.*
    FROM cand c
    WHERE c."CandDistance" <= 20000
      AND ((SELECT cutoff FROM cut) IS NULL OR c."CandDistance" <= (SELECT cutoff FROM cut))
    ORDER BY c."CandDistance", c."CreatedAt" DESC, c."Id"
    LIMIT 20 OFFSET 0
)
SELECT p."Id", p."Title", p."CandDistance" AS distance_meters
FROM nearest p
ORDER BY distance_meters, p."CreatedAt" DESC, p."Id";
