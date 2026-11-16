using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAgencyQrAndProfileEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "QrCode",
                table: "Agencies",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AgencyProfileDailyStats",
                columns: table => new
                {
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Channel = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgencyProfileDailyStats", x => new { x.AgencyId, x.Day, x.Type, x.Channel, x.Source });
                });

            migrationBuilder.CreateTable(
                name: "AgencyProfileEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AgencyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Channel = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ViewerKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Bucket = table.Column<long>(type: "bigint", nullable: false),
                    OccurredAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgencyProfileEvents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "UX_Agencies_QrCode",
                table: "Agencies",
                column: "QrCode",
                unique: true,
                filter: "\"QrCode\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AgencyProfileEvents_Agency_OccurredAt",
                table: "AgencyProfileEvents",
                columns: new[] { "AgencyId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AgencyProfileEvents_OccurredAt",
                table: "AgencyProfileEvents",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "UX_AgencyProfileEvents_Dedupe",
                table: "AgencyProfileEvents",
                columns: new[] { "AgencyId", "Type", "Channel", "ViewerKeyHash", "Bucket" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AgencyProfileDailyStats");

            migrationBuilder.DropTable(
                name: "AgencyProfileEvents");

            migrationBuilder.DropIndex(
                name: "UX_Agencies_QrCode",
                table: "Agencies");

            migrationBuilder.DropColumn(
                name: "QrCode",
                table: "Agencies");
        }
    }
}
