using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <summary>
    /// Turkish (tr) becomes the fourth supported language.
    ///  1. ListingTranslations.TargetLanguage may now be 'tr' (the check constraint is widened).
    ///  2. Properties.SearchText folds Turkish letters (ı İ → i, ş → s, ç → c, ğ → g) so "Istanbul",
    ///     "İstanbul", "Igdir" and "Iğdır" are searchable however they are typed. A stored generated
    ///     column cannot be altered in place, so it is dropped and re-added together with its trigram
    ///     index. This rewrites Properties once under a lock: the table is small today, deploy it in a
    ///     quiet moment. No data is lost (SearchText is derived).
    /// Down restores the previous expression and constraint; it first deletes the cached 'tr' rows of
    /// ListingTranslations (derived machine translations, rebuilt on demand; the original text is never
    /// stored there), because the old constraint would reject them.
    /// </summary>
    public partial class AddTurkishSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ListingTranslations_TargetLanguage",
                table: "ListingTranslations");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ListingTranslations_TargetLanguage",
                table: "ListingTranslations",
                sql: "\"TargetLanguage\" IN ('ar', 'de', 'en', 'tr')");

            // A stored generated column's expression cannot be altered in place: drop it (and with it the
            // trigram index) and add it again, then rebuild the index exactly as the original migration did.
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_Properties_SearchText_Trigram\";");

            migrationBuilder.DropColumn(
                name: "SearchText",
                table: "Properties");

            migrationBuilder.AddColumn<string>(
                name: "SearchText",
                table: "Properties",
                type: "text",
                nullable: false,
                computedColumnSql: "translate(regexp_replace(coalesce(\"Title\", '') || ' ' || coalesce(\"Description\", '') || ' ' || coalesce(\"City\", '') || ' ' || coalesce(\"Region\", '') || ' ' || coalesce(\"DistrictText\", '') || ' ' || coalesce(\"NeighborhoodText\", ''), '[\\u064B-\\u065F\\u0670\\u0640]', '', 'g'), 'أإآٱىةؤئ٠١٢٣٤٥٦٧٨٩۰۱۲۳۴۵۶۷۸۹ıİşŞçÇğĞ', 'اااايهوي01234567890123456789iissccgg')",
                stored: true);

            migrationBuilder.Sql("""
                CREATE INDEX IF NOT EXISTS "IX_Properties_SearchText_Trigram"
                ON "Properties" USING GIN ("SearchText" gin_trgm_ops);
            """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM \"ListingTranslations\" WHERE \"TargetLanguage\" = 'tr';");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ListingTranslations_TargetLanguage",
                table: "ListingTranslations");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ListingTranslations_TargetLanguage",
                table: "ListingTranslations",
                sql: "\"TargetLanguage\" IN ('ar', 'de', 'en')");

            // A stored generated column's expression cannot be altered in place: drop it (and with it the
            // trigram index) and add it again, then rebuild the index exactly as the original migration did.
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_Properties_SearchText_Trigram\";");

            migrationBuilder.DropColumn(
                name: "SearchText",
                table: "Properties");

            migrationBuilder.AddColumn<string>(
                name: "SearchText",
                table: "Properties",
                type: "text",
                nullable: false,
                computedColumnSql: "translate(regexp_replace(coalesce(\"Title\", '') || ' ' || coalesce(\"Description\", '') || ' ' || coalesce(\"City\", '') || ' ' || coalesce(\"Region\", '') || ' ' || coalesce(\"DistrictText\", '') || ' ' || coalesce(\"NeighborhoodText\", ''), '[\\u064B-\\u065F\\u0670\\u0640]', '', 'g'), 'أإآٱىةؤئ٠١٢٣٤٥٦٧٨٩۰۱۲۳۴۵۶۷۸۹', 'اااايهوي01234567890123456789')",
                stored: true);

            migrationBuilder.Sql("""
                CREATE INDEX IF NOT EXISTS "IX_Properties_SearchText_Trigram"
                ON "Properties" USING GIN ("SearchText" gin_trgm_ops);
            """);
        }
    }
}
