using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Migrations;

/// <summary>
/// R-04: the GiST index behind every public spatial search on "PublicGeoLocation". Partial, with the same predicate as
/// IX_Properties_GeoLocation_Published (published, not deleted, has a point), because every public search carries that
/// predicate. Built CONCURRENTLY so listing writes are not blocked while it is built.
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261217200100_AddPropertyPublicGeoLocationIndex")]
public sealed class AddPropertyPublicGeoLocationIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE INDEX CONCURRENTLY IF NOT EXISTS "IX_Properties_PublicGeoLocation_Published"
            ON "Properties" USING GIST ("PublicGeoLocation")
            WHERE "IsPublished" = TRUE
              AND "IsDeleted" = FALSE
              AND "PublicGeoLocation" IS NOT NULL;
            """,
            suppressTransaction: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP INDEX CONCURRENTLY IF EXISTS "IX_Properties_PublicGeoLocation_Published";
            """,
            suppressTransaction: true);
    }
}
