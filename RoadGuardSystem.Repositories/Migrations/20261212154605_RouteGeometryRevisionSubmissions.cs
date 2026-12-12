using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class RouteGeometryRevisionSubmissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_RoadGeometryDrafts_ProjectSubmission",
                table: "RoadGeometryDrafts");

            migrationBuilder.CreateIndex(
                name: "UX_RoadGeometryDrafts_ProjectSubmission",
                table: "RoadGeometryDrafts",
                column: "ProjectId",
                unique: true,
                filter: "[Status] IN (N'SUBMITTED', N'REJECTED')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Never discard review history to restore the older one-submission index.
            migrationBuilder.Sql("""
                IF EXISTS (
                    SELECT ProjectId FROM dbo.RoadGeometryDrafts
                    WHERE SubmittedAt IS NOT NULL
                    GROUP BY ProjectId HAVING COUNT_BIG(*) > 1
                )
                    THROW 53281, 'Cannot downgrade route review index: multiple submitted dossiers exist. Preserve history and use a forward recovery.', 1;
                """);

            migrationBuilder.DropIndex(
                name: "UX_RoadGeometryDrafts_ProjectSubmission",
                table: "RoadGeometryDrafts");

            migrationBuilder.CreateIndex(
                name: "UX_RoadGeometryDrafts_ProjectSubmission",
                table: "RoadGeometryDrafts",
                column: "ProjectId",
                unique: true,
                filter: "[SubmittedAt] IS NOT NULL");
        }
    }
}
