using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <summary>
    /// Keyword search for short-stay listings (short-stay search audit S01/S02, 2026-11-14). Adds the stored generated
    /// column <c>ShortStayListings.SearchText</c> (title, description and city with Arabic spelling variants folded, the
    /// same rule as <c>Properties.SearchText</c>) and its GIN trigram index, so "شقه" finds "شقة" and one matching word is
    /// enough. Reason: the table had no searchable text column at all, and the folding cannot be done in a query without
    /// one (plain ILIKE does not fold the alef, yeh and teh marbuta variants).
    ///
    /// Impact: ShortStayListings is rewritten once under a lock while the column is added; it is a small table (one row
    /// per listing, no photos or bookings in it), so the lock is short. No data is lost or changed: SearchText is derived.
    ///
    /// Rollback: Down drops the index and the column. Rolling the application back without running Down is safe: the old
    /// code never reads the column.
    /// </summary>
    public partial class AddShortStaySearchText : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SearchText",
                table: "ShortStayListings",
                type: "text",
                nullable: false,
                computedColumnSql: "translate(regexp_replace(coalesce(\"Title\", '') || ' ' || coalesce(\"Description\", '') || ' ' || coalesce(\"City\", ''), '[\\u064B-\\u065F\\u0670\\u0640]', '', 'g'), 'أإآٱىةؤئ٠١٢٣٤٥٦٧٨٩۰۱۲۳۴۵۶۷۸۹ıİşŞçÇğĞ', 'اااايهوي01234567890123456789iissccgg')",
                stored: true);

            migrationBuilder.Sql("""
                CREATE INDEX IF NOT EXISTS "IX_ShortStayListings_SearchText_Trigram"
                ON "ShortStayListings" USING GIN ("SearchText" gin_trgm_ops);
            """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_ShortStayListings_SearchText_Trigram\";");

            migrationBuilder.DropColumn(
                name: "SearchText",
                table: "ShortStayListings");
        }
    }
}
