using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLeadConsentEvidenceAndErasure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "MarketingConsentAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "MarketingConsentWithdrawnAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PersonalDataErasedAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PrivacyPolicyVersion",
                table: "PublicLeads",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MarketingConsentAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "MarketingConsentWithdrawnAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "PersonalDataErasedAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "PrivacyPolicyVersion",
                table: "PublicLeads");
        }
    }
}
