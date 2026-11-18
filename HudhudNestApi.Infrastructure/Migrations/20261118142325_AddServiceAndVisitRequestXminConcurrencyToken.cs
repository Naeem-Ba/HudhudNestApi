using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HudhudNestApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddServiceAndVisitRequestXminConcurrencyToken : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Deliberately empty, same reasoning as AddPropertyXminConcurrencyToken.cs and
            // AddValuationInquiryAndInvitationXminConcurrencyToken.cs. `xmin` is a PostgreSQL
            // SYSTEM column present on every table already; `ALTER TABLE ... ADD COLUMN "xmin"`
            // fails outright. The scaffolded AddColumn calls were removed for that reason.
            //
            // This migration exists only so the EF model snapshot picks up the new IsRowVersion()
            // mapping on ServiceRequests and VisitRequests (platform audit 2026-11-18, HN-11).
            // No schema change, no data change, safe to run on a live database.
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // See Up(): nothing was added, so there is nothing to remove.
        }
    }
}
