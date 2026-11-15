using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <summary>
    /// Floor filter in saved searches (2026-11-15). Adds two nullable integer columns, <c>FloorFrom</c> and <c>FloorTo</c>, to
    /// <c>SavedSearches</c>. Reason: the floor filter of the property list could not be kept in a saved search or its alerts
    /// because the table had no field for it. Null means "any floor", so every existing row keeps matching exactly as before.
    ///
    /// Impact: adding a nullable column without a default is a metadata-only change in PostgreSQL (no table rewrite, no long
    /// lock). No data is changed.
    ///
    /// Rollback: Down drops both columns. Rolling the application back without running Down is safe: the old code never
    /// reads them.
    /// </summary>
    public partial class AddFloorToSavedSearches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "FloorFrom",
                table: "SavedSearches",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FloorTo",
                table: "SavedSearches",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FloorFrom",
                table: "SavedSearches");

            migrationBuilder.DropColumn(
                name: "FloorTo",
                table: "SavedSearches");
        }
    }
}
