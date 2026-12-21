using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class SurveyPlanParallelActiveScopes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_SurveyPlans_ActiveScope",
                table: "SurveyPlans",
                columns: new[] { "ProjectId", "RoadSectionId", "SurveyType" },
                filter: "[Status] IN (1, 2, 3)");

            migrationBuilder.DropIndex(
                name: "UX_SurveyPlans_ActiveScope",
                table: "SurveyPlans");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // SQL Server refuses the downgrade if multiple active plans share a key.
            migrationBuilder.CreateIndex(
                name: "UX_SurveyPlans_ActiveScope",
                table: "SurveyPlans",
                columns: new[] { "ProjectId", "RoadSectionId", "SurveyType" },
                unique: true,
                filter: "[Status] IN (1, 2, 3)");

            migrationBuilder.DropIndex(
                name: "IX_SurveyPlans_ActiveScope",
                table: "SurveyPlans");
        }
    }
}
