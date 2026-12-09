using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLeadEscalationState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "CustomerFollowUpNoticeAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "EscalationCheckedAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EscalationRounds",
                table: "PublicLeads",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastEscalatedAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastEscalationOutcome",
                table: "PublicLeads",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ResponseTargetAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ResponseTargetBreachedAt",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UnhandledSince",
                table: "PublicLeads",
                type: "timestamp without time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CustomerFollowUpNoticeAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "EscalationCheckedAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "EscalationRounds",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "LastEscalatedAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "LastEscalationOutcome",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "ResponseTargetAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "ResponseTargetBreachedAt",
                table: "PublicLeads");

            migrationBuilder.DropColumn(
                name: "UnhandledSince",
                table: "PublicLeads");
        }
    }
}
