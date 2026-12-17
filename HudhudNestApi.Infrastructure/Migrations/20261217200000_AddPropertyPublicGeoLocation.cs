using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Migrations;

/// <summary>
/// R-04 (SEO/privacy audit): the point that PUBLIC spatial searches filter, order and measure on.
///
/// "GeoLocation" is the exact point and stays untouched (owner and admin views, and the data itself). The new
/// generated column "PublicGeoLocation" is what the public may know:
///   - a listing whose exact spot is hidden from the public (the office flag HideExactLocation, or any listing without an
///     office, see Property.HidesExactLocationFromPublic): the CENTRE of its public grid cell, the same snapping as
///     LocationPrivacy.Approximate (cell 0.005 degrees, floor then half a cell, 6 decimals);
///   - every other listing: the exact point, exactly like "GeoLocation".
/// Because it is a STORED generated column the database recomputes it whenever Latitude, Longitude, HideExactLocation or
/// AgencyId change (including the ON DELETE SET NULL of an office), so no application code can forget it.
///
/// The arithmetic is done on numeric (the columns are numeric(9,6)), the same type family as C# decimal, so the SQL cell
/// and LocationPrivacy.Approximate agree exactly; a test compares them. Additive: no existing column or index is changed.
/// Adding a STORED generated column rewrites the table once under an ACCESS EXCLUSIVE lock (measured in the PR).
/// The index is a separate migration because it is built CONCURRENTLY (outside a transaction).
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261217200000_AddPropertyPublicGeoLocation")]
public sealed class AddPropertyPublicGeoLocation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE "Properties"
            ADD COLUMN IF NOT EXISTS "PublicGeoLocation" geography(Point, 4326)
            GENERATED ALWAYS AS (
                CASE
                    WHEN "Latitude" IS NULL OR "Longitude" IS NULL THEN NULL
                    WHEN "HideExactLocation" OR "AgencyId" IS NULL THEN
                        ST_SetSRID(
                            ST_MakePoint(
                                round(floor("Longitude" / 0.005) * 0.005 + 0.0025, 6)::double precision,
                                round(floor("Latitude" / 0.005) * 0.005 + 0.0025, 6)::double precision),
                            4326)::geography
                    ELSE
                        ST_SetSRID(
                            ST_MakePoint("Longitude"::double precision, "Latitude"::double precision),
                            4326)::geography
                END
            ) STORED;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE "Properties" DROP COLUMN IF EXISTS "PublicGeoLocation";
            """);
    }
}
