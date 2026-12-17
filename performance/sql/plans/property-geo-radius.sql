EXPLAIN (ANALYZE, BUFFERS, VERBOSE, SETTINGS, FORMAT JSON)
-- Mirrors PropertyGeoSearchRepository (R-04): every spatial operation is on the PUBLIC point, "PublicGeoLocation".
-- Step 1 learns how far the (pageSize + offset)-th nearest listing is; step 2 takes every row up to that distance
-- (including ties) and orders it by (distance, newest, id) so paging is stable.
WITH knn AS MATERIALIZED (
    SELECT ST_Distance(
               p."PublicGeoLocation",
               ST_SetSRID(ST_MakePoint(36.2765, 33.5138), 4326)::geography) AS d
    FROM "Properties" p
    WHERE NOT p."IsDeleted"
      AND p."IsPublished"
      AND (p."ExpiresAt" IS NULL OR p."ExpiresAt" > now())
      AND p."PublicGeoLocation" IS NOT NULL
    ORDER BY p."PublicGeoLocation" <->
             ST_SetSRID(ST_MakePoint(36.2765, 33.5138), 4326)::geography
    LIMIT 20
),
nearest AS (
    SELECT p.*
    FROM "Properties" p
    WHERE NOT p."IsDeleted"
      AND p."IsPublished"
      AND (p."ExpiresAt" IS NULL OR p."ExpiresAt" > now())
      AND p."PublicGeoLocation" IS NOT NULL
      AND ST_DWithin(
            p."PublicGeoLocation",
            ST_SetSRID(ST_MakePoint(36.2765, 33.5138), 4326)::geography,
            LEAST(20000::double precision, (SELECT max(d) FROM knn) + 0.001))
    ORDER BY ST_Distance(
                 p."PublicGeoLocation",
                 ST_SetSRID(ST_MakePoint(36.2765, 33.5138), 4326)::geography),
             p."CreatedAt" DESC, p."Id"
    LIMIT 20 OFFSET 0
)
SELECT p."Id", p."Title",
       ST_Distance(
         p."PublicGeoLocation",
         ST_SetSRID(ST_MakePoint(36.2765, 33.5138), 4326)::geography) AS distance_meters
FROM nearest p
ORDER BY distance_meters, p."CreatedAt" DESC, p."Id";
