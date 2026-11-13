using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <summary>
    /// The street (and the nearest landmark) become searchable. <c>Properties.SearchText</c> is the stored generated
    /// column the keyword search reads; until now it held the title, description, city, region and the typed
    /// district/neighborhood, but NOT <c>Street</c>, so "شارع بغداد" or a part of it found nothing even when
    /// the listing's street was exactly that (search audit S02, 2026-11-13).
    ///
    /// A stored generated column's expression cannot be altered in place (EF's AlterColumn silently does nothing on
    /// Npgsql), so it is dropped and added again together with its trigram index. Impact: Properties is rewritten
    /// once under a lock; the table is small today, so run it in a quiet moment. No data is lost: SearchText is
    /// derived from other columns. It runs after AddTurkishSupport, which rewrites the same column; deploying both
    /// with one Migrator run applies both in order.
    ///
    /// Rollback: Down restores the previous expression (and the index). Rolling the application back without
    /// running Down is safe: the old code ignores the extra text, and street searches simply stop matching.
    /// </summary>
    public partial class AddStreetAndLandmarkToSearchText : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            Rebuild(migrationBuilder, "translate(regexp_replace(coalesce(\"Title\", '') || ' ' || coalesce(\"Description\", '') || ' ' || coalesce(\"Street\", '') || ' ' || coalesce(\"NearestLandmark\", '') || ' ' || coalesce(\"City\", '') || ' ' || coalesce(\"Region\", '') || ' ' || coalesce(\"DistrictText\", '') || ' ' || coalesce(\"NeighborhoodText\", ''), '[\\u064B-\\u065F\\u0670\\u0640]', '', 'g'), 'أإآٱىةؤئ٠١٢٣٤٥٦٧٨٩۰۱۲۳۴۵۶۷۸۹ıİşŞçÇğĞ', 'اااايهوي01234567890123456789iissccgg')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            Rebuild(migrationBuilder, "translate(regexp_replace(coalesce(\"Title\", '') || ' ' || coalesce(\"Description\", '') || ' ' || coalesce(\"City\", '') || ' ' || coalesce(\"Region\", '') || ' ' || coalesce(\"DistrictText\", '') || ' ' || coalesce(\"NeighborhoodText\", ''), '[\\u064B-\\u065F\\u0670\\u0640]', '', 'g'), 'أإآٱىةؤئ٠١٢٣٤٥٦٧٨٩۰۱۲۳۴۵۶۷۸۹ıİşŞçÇğĞ', 'اااايهوي01234567890123456789iissccgg')");
        }

        private static void Rebuild(MigrationBuilder migrationBuilder, string computedColumnSql)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_Properties_SearchText_Trigram\";");

            migrationBuilder.DropColumn(
                name: "SearchText",
                table: "Properties");

            migrationBuilder.AddColumn<string>(
                name: "SearchText",
                table: "Properties",
                type: "text",
                nullable: false,
                computedColumnSql: computedColumnSql,
                stored: true);

            migrationBuilder.Sql("""
                CREATE INDEX IF NOT EXISTS "IX_Properties_SearchText_Trigram"
                ON "Properties" USING GIN ("SearchText" gin_trgm_ops);
            """);
        }
    }
}
