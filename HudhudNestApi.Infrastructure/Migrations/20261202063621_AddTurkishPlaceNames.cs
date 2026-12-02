using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTurkishPlaceNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "NameTr",
                table: "Neighborhoods",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NameTr",
                table: "Locations",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NameTr",
                table: "Governorates",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NameTr",
                table: "Districts",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            // Established Turkish names of Syria and its 14 governorates (Turkish exonyms: Şam, Halep, Humus ...).
            // Districts and neighborhoods stay NULL: clients fall back to the English transliteration, which is how
            // Turkish writes them. The catalog row (Locations) and the original table (Governorates) are kept equal,
            // and the catalog search text gains the folded Turkish form (same output as LocationTextNormalizer.Normalize,
            // precomputed) so typing "Şam" or "Halep" finds the place.
            migrationBuilder.Sql("""
                CREATE TEMP TABLE _tr_names (en text PRIMARY KEY, tr text NOT NULL, folded text NOT NULL) ON COMMIT DROP;
                INSERT INTO _tr_names (en, tr, folded) VALUES
                ('Damascus', 'Şam', 'sam'),
                ('Rural Damascus', 'Şam Kırsalı', 'sam kirsali'),
                ('Aleppo', 'Halep', 'halep'),
                ('Homs', 'Humus', 'humus'),
                ('Hama', 'Hama', 'hama'),
                ('Latakia', 'Lazkiye', 'lazkiye'),
                ('Tartus', 'Tartus', 'tartus'),
                ('Al-Hasakah', 'Haseke', 'haseke'),
                ('Deir ez-Zor', 'Deyrizor', 'deyrizor'),
                ('Raqqa', 'Rakka', 'rakka'),
                ('Idlib', 'İdlib', 'idlib'),
                ('Daraa', 'Dera', 'dera'),
                ('Quneitra', 'Kuneytra', 'kuneytra'),
                ('As-Suwayda', 'Süveyda', 'suveyda');

                UPDATE "Governorates" g SET "NameTr" = t.tr
                FROM _tr_names t
                WHERE g."NameEn" = t.en AND g."CountryCode" = 'SY' AND g."NameTr" IS NULL;

                UPDATE "Locations" l SET "NameTr" = g."NameTr",
                    "SearchText" = CASE WHEN (' ' || l."SearchText" || ' ') LIKE ('% ' || t.folded || ' %')
                                        THEN l."SearchText" ELSE btrim(l."SearchText" || ' ' || t.folded) END
                FROM "Governorates" g JOIN _tr_names t ON t.en = g."NameEn"
                WHERE l."LegacyGovernorateId" = g."Id" AND l."NameTr" IS NULL AND g."NameTr" IS NOT NULL;

                UPDATE "Locations" SET "NameTr" = 'Suriye',
                    "SearchText" = CASE WHEN (' ' || "SearchText" || ' ') LIKE '% suriye %' THEN "SearchText" ELSE btrim("SearchText" || ' suriye') END
                WHERE "Type" = 'Country' AND "CountryCode" = 'SY' AND "NameTr" IS NULL;
                """);

            // An English name written in Arabic letters is the reason a place stays untranslated in en/de/tr. The one
            // known case gets its established spelling; any other copy of the Arabic name into NameEn is cleared, so
            // clients fall back to the Arabic name openly and the admin catalog shows the gap instead of hiding it.
            migrationBuilder.Sql("""
                UPDATE "Locations" SET "NameEn" = 'Jdeidat Artouz',
                    "SearchText" = CASE WHEN (' ' || "SearchText" || ' ') LIKE '% jdeidat artouz %' THEN "SearchText" ELSE btrim("SearchText" || ' jdeidat artouz') END
                WHERE "NameEn" = 'جديدة عرطوز';
                UPDATE "Districts" SET "NameEn" = 'Jdeidat Artouz' WHERE "NameEn" = 'جديدة عرطوز';
                UPDATE "Neighborhoods" SET "NameEn" = 'Jdeidat Artouz' WHERE "NameEn" = 'جديدة عرطوز';

                UPDATE "Locations" SET "NameEn" = '' WHERE "NameEn" ~ '[\u0600-\u06FF]' AND "NameEn" = "NameAr";
                UPDATE "Districts" SET "NameEn" = '' WHERE "NameEn" ~ '[\u0600-\u06FF]' AND "NameEn" = "NameAr";
                UPDATE "Neighborhoods" SET "NameEn" = '' WHERE "NameEn" ~ '[\u0600-\u06FF]' AND "NameEn" = "NameAr";
                UPDATE "Governorates" SET "NameEn" = '' WHERE "NameEn" ~ '[\u0600-\u06FF]' AND "NameEn" = "NameAr";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The NameEn corrections are kept on purpose (they are fixes, not schema). The Turkish forms appended to
            // the search text are harmless after the columns are dropped and are rebuilt on the next rename.
            migrationBuilder.DropColumn(
                name: "NameTr",
                table: "Neighborhoods");

            migrationBuilder.DropColumn(
                name: "NameTr",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "NameTr",
                table: "Governorates");

            migrationBuilder.DropColumn(
                name: "NameTr",
                table: "Districts");
        }
    }
}
