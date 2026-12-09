using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPublicLeadTrackingCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TrackingCodeHash",
                table: "PublicLeads",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TrackingCodeIssuedAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TrackingKeyVersion",
                table: "PublicLeads",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TrackingCodeHash",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "TrackingCodeIssuedAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "TrackingKeyVersion",
                table: "PublicLeads");
        }
    }
}
