using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class FieldPointIncidentDispositions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_FieldRepairPoints_State",
                table: "FieldRepairPoints");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FieldRepairPointEntries_Payload",
                table: "FieldRepairPointEntries");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FieldRepairPoints_State",
                table: "FieldRepairPoints",
                sql: "[State] IN ('RECORDED','ASSESSED','IN_PROGRESS','FINISHED','PENDING_REVIEW','SUPPLEMENT_REQUIRED','CONFIRMED','INCIDENT_REVIEW','NORMAL_REQUIRED','SOURCE_REJECTED') AND [RuleVersion]=2");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FieldRepairPointEntries_Payload",
                table: "FieldRepairPointEntries",
                sql: "ISJSON([PayloadJson])=1 AND [Kind] IN ('ASSESSMENT','START','FINISH','SUBMISSION','REVIEWED','SUPPLEMENT_REQUIRED','CONFIRMED','INCIDENT','STOP_ORDER','RESULT_REJECTED','DISPOSITION')");
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER dbo.TR_FieldRepairPoints_Disposition
                ON dbo.FieldRepairPoints AFTER INSERT, UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.Id=i.Id
                        WHERE d.State IN ('NORMAL_REQUIRED','SOURCE_REJECTED') AND i.State<>d.State)
                        THROW 53323, 'A non-success disposition cannot be reopened or converted to success.', 1;
                    IF EXISTS (SELECT 1 FROM inserted i LEFT JOIN deleted d ON d.Id=i.Id
                        WHERE i.State IN ('INCIDENT_REVIEW','NORMAL_REQUIRED','SOURCE_REJECTED') AND
                          (i.StartOriginId IS NULL OR d.Id IS NULL OR
                           (i.State<>d.State AND NOT EXISTS
                            (SELECT 1 FROM dbo.FieldRepairPointEntries e WHERE e.PointId=i.Id AND e.ProjectId=i.ProjectId AND
                               ((i.State='INCIDENT_REVIEW' AND e.Kind IN ('INCIDENT','RESULT_REJECTED','STOP_ORDER')) OR
                                (i.State IN ('NORMAL_REQUIRED','SOURCE_REJECTED') AND e.Kind='DISPOSITION' AND
                                  JSON_VALUE(e.PayloadJson,'$.disposition')=i.State))))))
                        THROW 53323, 'A retained incident and explicit disposition receipt chain are required.', 1;
                    IF EXISTS (SELECT 1 FROM inserted i LEFT JOIN deleted d ON d.Id=i.Id
                        JOIN dbo.FieldDiscoveries s ON s.Id=i.Id
                        WHERE i.State IN ('NORMAL_REQUIRED','SOURCE_REJECTED') AND (d.Id IS NULL OR i.State<>d.State) AND
                         ((i.State='NORMAL_REQUIRED' AND (s.State NOT IN ('KEEP_NEW','LINK_EXISTING') OR s.DefectId IS NULL)) OR
                          (i.State='SOURCE_REJECTED' AND (s.State<>'REJECT' OR s.DefectId IS NOT NULL))))
                        THROW 53323, 'A matching explicit source decision is required; dispositions do not close a Defect.', 1;
                    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.Id=i.Id
                        WHERE d.State='INCIDENT_REVIEW' AND i.State NOT IN ('INCIDENT_REVIEW','NORMAL_REQUIRED','SOURCE_REJECTED'))
                        THROW 53323, 'Incident review cannot resume the old execution or fabricate successful completion.', 1;
                END
                """);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.FieldRepairPoints WHERE State IN ('INCIDENT_REVIEW','NORMAL_REQUIRED','SOURCE_REJECTED')) OR
                   EXISTS (SELECT 1 FROM dbo.FieldRepairPointEntries WHERE Kind IN ('INCIDENT','STOP_ORDER','RESULT_REJECTED','DISPOSITION'))
                    THROW 53324, 'Retained incident history prevents destructive downgrade.', 1;
                DROP TRIGGER IF EXISTS dbo.TR_FieldRepairPoints_Disposition;
                """);
            migrationBuilder.DropCheckConstraint(
                name: "CK_FieldRepairPoints_State",
                table: "FieldRepairPoints");

            migrationBuilder.DropCheckConstraint(
                name: "CK_FieldRepairPointEntries_Payload",
                table: "FieldRepairPointEntries");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FieldRepairPoints_State",
                table: "FieldRepairPoints",
                sql: "[State] IN ('RECORDED','ASSESSED','IN_PROGRESS','FINISHED','PENDING_REVIEW','SUPPLEMENT_REQUIRED','CONFIRMED') AND [RuleVersion]=2");

            migrationBuilder.AddCheckConstraint(
                name: "CK_FieldRepairPointEntries_Payload",
                table: "FieldRepairPointEntries",
                sql: "ISJSON([PayloadJson])=1 AND [Kind] IN ('ASSESSMENT','START','FINISH','SUBMISSION','REVIEWED','SUPPLEMENT_REQUIRED','CONFIRMED')");
        }
    }
}
