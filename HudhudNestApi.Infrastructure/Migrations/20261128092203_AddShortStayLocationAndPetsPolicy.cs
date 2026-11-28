using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddShortStayLocationAndPetsPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LocationId",
                table: "ShortStayListings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PetsPolicy",
                table: "ShortStayListings",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "NotAllowed");

            // Rows keep their meaning: a listing that allowed pets under the old yes/no flag is "Allowed".
            migrationBuilder.Sql(
                "UPDATE \"ShortStayListings\" SET \"PetsPolicy\" = 'Allowed' WHERE \"AllowsPets\" = TRUE;");

            migrationBuilder.CreateIndex(
                name: "IX_ShortStayListings_LocationId",
                table: "ShortStayListings",
                column: "LocationId",
                filter: "\"LocationId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_ShortStayListings_Locations_LocationId",
                table: "ShortStayListings",
                column: "LocationId",
                principalTable: "Locations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ShortStayListings_Locations_LocationId",
                table: "ShortStayListings");

            migrationBuilder.DropIndex(
                name: "IX_ShortStayListings_LocationId",
                table: "ShortStayListings");

            migrationBuilder.DropColumn(
                name: "LocationId",
                table: "ShortStayListings");

            migrationBuilder.DropColumn(
                name: "PetsPolicy",
                table: "ShortStayListings");
        }
    }
}
