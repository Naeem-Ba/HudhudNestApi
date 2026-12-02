using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddListingDateIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Expression indexes (the EF model cannot describe them): the two dates the list is ordered and filtered
            // by (ListingDateWindow.ActivityKey / PublishedKey). Same predicate as IX_Properties_PublicList_Count, so
            // only listings that can be shown are indexed. Id last: the page order breaks ties by Id.
            migrationBuilder.Sql(@"
CREATE INDEX IF NOT EXISTS ""IX_Properties_Public_ActivityDate""
    ON ""Properties"" ((COALESCE(""RenewedAt"", ""PublishedAt"", ""CreatedAt"")) DESC, ""Id"")
    WHERE NOT ""IsDeleted"" AND ""IsPublished"" AND ""Status"" IN ('Available', 'Reserved');");
            migrationBuilder.Sql(@"
CREATE INDEX IF NOT EXISTS ""IX_Properties_Public_PublishedDate""
    ON ""Properties"" ((COALESCE(""PublishedAt"", ""CreatedAt"")) DESC, ""Id"")
    WHERE NOT ""IsDeleted"" AND ""IsPublished"" AND ""Status"" IN ('Available', 'Reserved');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP INDEX IF EXISTS ""IX_Properties_Public_PublishedDate"";");
            migrationBuilder.Sql(@"DROP INDEX IF EXISTS ""IX_Properties_Public_ActivityDate"";");
        }
    }
}
