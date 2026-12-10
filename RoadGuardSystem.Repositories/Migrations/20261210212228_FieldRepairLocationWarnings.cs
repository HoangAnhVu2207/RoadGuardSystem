using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class FieldRepairLocationWarnings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LocationComparisonJson",
                table: "FieldInspectionSubmissions",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "TargetLatitude",
                table: "FieldInspectionAssignments",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "TargetLongitude",
                table: "FieldInspectionAssignments",
                type: "float",
                nullable: true);

            ApplyReviewScope(migrationBuilder, allowReject: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            ApplyReviewScope(migrationBuilder, allowReject: false);

            migrationBuilder.DropColumn(
                name: "LocationComparisonJson",
                table: "FieldInspectionSubmissions");

            migrationBuilder.DropColumn(
                name: "TargetLatitude",
                table: "FieldInspectionAssignments");

            migrationBuilder.DropColumn(
                name: "TargetLongitude",
                table: "FieldInspectionAssignments");
        }

        private static void ApplyReviewScope(MigrationBuilder migrationBuilder, bool allowReject)
        {
            var decisions = allowReject ? "'CONFIRM','NO_DEFECT','SUPPLEMENT','REJECT'" : "'CONFIRM','NO_DEFECT','SUPPLEMENT'";
            var requiresReceipt = allowReject ? "i.Decision IN ('SUPPLEMENT','REJECT')" : "i.Decision='SUPPLEMENT'";
            migrationBuilder.Sql($"""
                CREATE OR ALTER TRIGGER [TR_FieldInspectionReviews_Scope] ON [dbo].[FieldInspectionReviews] AFTER INSERT AS
                BEGIN
                  SET NOCOUNT ON;
                  IF EXISTS (SELECT 1 FROM inserted i LEFT JOIN FieldInspectionTasks t ON t.Id=i.TaskId
                    WHERE t.Id IS NULL OR t.ProjectId<>i.ProjectId OR t.LifecycleVersion<>2
                    OR NOT EXISTS (SELECT 1 FROM FieldInspectionSubmissions s WHERE s.Id=i.SubmissionId AND s.TaskId=i.TaskId AND s.ProjectId=i.ProjectId)
                    OR i.Decision NOT IN ({decisions}) OR LEN(LTRIM(RTRIM(i.Reason)))=0
                    OR ({requiresReceipt} AND i.ReceiptActivation NOT IN ('AWAITING_OWNER_RECEIPT_PROTOCOL','BUSINESS_ACK_REQUIRED')))
                    THROW 51131, 'FIELD history scope, lineage or provenance is invalid.', 1;
                END
                """);
        }
    }
}
