using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class OfflineFieldPolicyPointBindings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DECLARE @definition nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID(N'dbo.TR_OfflineOperationResults_Scope'));
                DECLARE @expected nvarchar(max)=N'CREATE TRIGGER [TR_OfflineOperationResults_Scope] ON [OfflineOperationResults] AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS(SELECT 1 FROM inserted i WHERE NOT EXISTS(SELECT 1 FROM OfflineOperationAdmissions a JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                    WHERE a.Id=i.AdmissionId AND a.ProjectId=i.ProjectId AND a.BatchId=i.BatchId AND b.OriginId=i.OriginId
                        AND (i.EffectId IS NULL OR i.EffectId=b.EffectId))
                OR (i.DurableAck=1 AND NOT EXISTS(SELECT 1 FROM OfflineOperationAdmissions pa
                    JOIN OfflineOperationBindings pb ON pb.Id=pa.BindingId
                    WHERE pa.Id=i.AdmissionId AND pb.Kind IN (''POINT_RECORD'',''POINT_SOURCE'',''POINT_ASSESSMENT'',''POINT_START'',''POINT_FINISH'',''POINT_SUBMISSION'',''POINT_INCIDENT''))
                    AND NOT EXISTS(SELECT 1 FROM OfflineOperationAdmissions a
                    JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                    JOIN FieldInspectionOperationOrigins c ON c.ProjectId=b.ProjectId AND c.OriginId=b.OriginId
                    WHERE a.Id=i.AdmissionId AND c.Kind=b.Kind AND c.TaskId=b.TaskId AND c.EffectId=i.EffectId
                        AND c.ContentHash=b.CorePayloadHash AND c.OriginalActorId=b.OriginalActorId
                        AND ((b.Kind=''FIELD_START'' AND EXISTS(SELECT 1 FROM FieldTaskStartOrigins e WHERE e.Id=c.EffectId
                            AND e.OperationOriginId=c.Id AND e.AssignmentId=b.AssignmentId))
                        OR (b.Kind=''FIELD_SUBMISSION'' AND EXISTS(SELECT 1 FROM FieldInspectionSubmissions e WHERE e.Id=c.EffectId
                            AND e.OperationOriginId=c.Id AND e.AssignmentId=b.AssignmentId))
                        OR (b.Kind=''FIELD_ACCEPT'' AND EXISTS(SELECT 1 FROM FieldInspectionTaskEvents e WHERE e.Id=c.EffectId
                            AND e.ProjectId=b.ProjectId AND e.TaskId=b.TaskId AND e.AssignmentId=b.AssignmentId
                            AND e.ActorId=b.OriginalActorId AND e.Kind=''ACCEPTED''))
                        OR (b.Kind=''REPAIR_ASSESSMENT'' AND EXISTS(SELECT 1 FROM RepairMeasurementAssessments e WHERE e.Id=c.EffectId
                            AND e.OperationOriginId=c.Id AND e.AssignmentId=b.AssignmentId AND e.ItemId=b.RepairResourceId))
                        OR (b.Kind=''REPAIR_EXECUTION_START'' AND EXISTS(SELECT 1 FROM RepairExecutionStarts e
                            JOIN RepairFieldTaskBindings f ON f.Id=e.BindingId WHERE e.Id=c.EffectId
                            AND e.OperationOriginId=c.Id AND f.AssignmentId=b.AssignmentId AND e.ItemId=b.RepairResourceId))
                        OR (b.Kind=''REPAIR_EXECUTION_FINISH'' AND EXISTS(SELECT 1 FROM RepairExecutionFinishes e
                            JOIN RepairFieldTaskBindings f ON f.Id=e.BindingId WHERE e.Id=c.EffectId
                            AND e.OperationOriginId=c.Id AND f.AssignmentId=b.AssignmentId AND e.ItemId=b.RepairResourceId)))))
                OR (i.DurableAck=1 AND EXISTS(SELECT 1 FROM OfflineOperationAdmissions a JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                    WHERE a.Id=i.AdmissionId AND b.Kind IN (''POINT_RECORD'',''POINT_SOURCE'',''POINT_ASSESSMENT'',''POINT_START'',''POINT_FINISH'',''POINT_SUBMISSION'',''POINT_INCIDENT'')) AND NOT EXISTS(
                    SELECT 1 FROM OfflineOperationAdmissions a JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                    JOIN FieldRepairPoints p ON p.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(b.EnvelopeJson,''$.point.pointId''))
                    WHERE a.Id=i.AdmissionId AND a.ProjectId=i.ProjectId AND b.ProjectId=i.ProjectId AND p.ProjectId=i.ProjectId
                      AND p.ParentTaskId=b.TaskId AND p.ParentAssignmentId=b.AssignmentId AND p.CrewId=b.OriginalActorId
                      AND b.EffectId=i.EffectId AND b.OriginId=i.OriginId AND b.RepairResourceId IS NULL
                      AND ((b.Kind=''POINT_RECORD'' AND p.Id=b.OriginId AND p.Id=b.EffectId)
                        OR (b.Kind=''POINT_SOURCE'' AND EXISTS(SELECT 1 FROM FieldDiscoveryEntries e
                            WHERE e.Id=b.EffectId AND e.ProjectId=b.ProjectId AND e.ObservationId=p.Id
                              AND e.OriginId=b.OriginId AND e.ActorId=b.OriginalActorId AND e.ContentHash=b.CorePayloadHash))
                        OR EXISTS(SELECT 1 FROM FieldRepairPointEntries e WHERE e.Id=b.EffectId AND e.ProjectId=b.ProjectId AND e.PointId=p.Id
                            AND e.OriginId=b.OriginId AND e.ActorId=b.OriginalActorId AND e.ContentHash=b.CorePayloadHash
                            AND e.Kind=CASE b.Kind WHEN ''POINT_ASSESSMENT'' THEN ''ASSESSMENT'' WHEN ''POINT_START'' THEN ''START''
                              WHEN ''POINT_FINISH'' THEN ''FINISH'' WHEN ''POINT_SUBMISSION'' THEN ''SUBMISSION'' WHEN ''POINT_INCIDENT'' THEN ''INCIDENT'' END)))))
                        THROW 51401, ''Offline retained source scope does not match.'', 1;
                END';
                -- SQL/EF may retain formatting and a terminal statement separator. No predicates are normalized away.
                SET @definition=REPLACE(@definition,'ALTER TRIGGER','CREATE TRIGGER');
                SET @definition=REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@definition,CHAR(13),''),CHAR(10),''),CHAR(9),''),' ',''),';','');
                SET @expected=REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@expected,CHAR(13),''),CHAR(10),''),CHAR(9),''),' ',''),';','');
                IF @definition IS NULL OR @definition COLLATE Latin1_General_100_BIN2 <> @expected COLLATE Latin1_General_100_BIN2
                    THROW 53326, 'Unrecognized offline result scope trigger; review before migration.', 1;
                """);
            migrationBuilder.Sql("""
                            ALTER TRIGGER [TR_OfflineOperationResults_Scope] ON [OfflineOperationResults] AFTER INSERT AS
                            BEGIN
                                SET NOCOUNT ON;
                                IF EXISTS(SELECT 1 FROM inserted i WHERE NOT EXISTS(SELECT 1 FROM OfflineOperationAdmissions a JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                                WHERE a.Id=i.AdmissionId AND a.ProjectId=i.ProjectId AND a.BatchId=i.BatchId AND b.OriginId=i.OriginId
                                    AND (i.EffectId IS NULL OR i.EffectId=b.EffectId))
                            OR (i.DurableAck=1 AND NOT EXISTS(SELECT 1 FROM OfflineOperationAdmissions pa
                                JOIN OfflineOperationBindings pb ON pb.Id=pa.BindingId
                                WHERE pa.Id=i.AdmissionId AND pb.Kind IN ('POINT_RECORD','POINT_SOURCE','POINT_ASSESSMENT','POINT_START','POINT_FINISH','POINT_SUBMISSION','POINT_INCIDENT','POINT_NORMAL_REFERRAL'))
                                AND NOT EXISTS(SELECT 1 FROM OfflineOperationAdmissions a
                                JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                                JOIN FieldInspectionOperationOrigins c ON c.ProjectId=b.ProjectId AND c.OriginId=b.OriginId
                                WHERE a.Id=i.AdmissionId AND c.Kind=b.Kind AND c.TaskId=b.TaskId AND c.EffectId=i.EffectId
                                    AND c.ContentHash=b.CorePayloadHash AND c.OriginalActorId=b.OriginalActorId
                                    AND ((b.Kind='FIELD_START' AND EXISTS(SELECT 1 FROM FieldTaskStartOrigins e WHERE e.Id=c.EffectId
                                        AND e.OperationOriginId=c.Id AND e.AssignmentId=b.AssignmentId))
                                    OR (b.Kind='FIELD_SUBMISSION' AND EXISTS(SELECT 1 FROM FieldInspectionSubmissions e WHERE e.Id=c.EffectId
                                        AND e.OperationOriginId=c.Id AND e.AssignmentId=b.AssignmentId))
                                    OR (b.Kind='FIELD_ACCEPT' AND EXISTS(SELECT 1 FROM FieldInspectionTaskEvents e WHERE e.Id=c.EffectId
                                        AND e.ProjectId=b.ProjectId AND e.TaskId=b.TaskId AND e.AssignmentId=b.AssignmentId
                                        AND e.ActorId=b.OriginalActorId AND e.Kind='ACCEPTED'))
                                    OR (b.Kind='REPAIR_ASSESSMENT' AND EXISTS(SELECT 1 FROM RepairMeasurementAssessments e WHERE e.Id=c.EffectId
                                        AND e.OperationOriginId=c.Id AND e.AssignmentId=b.AssignmentId AND e.ItemId=b.RepairResourceId))
                                    OR (b.Kind='REPAIR_EXECUTION_START' AND EXISTS(SELECT 1 FROM RepairExecutionStarts e
                                        JOIN RepairFieldTaskBindings f ON f.Id=e.BindingId WHERE e.Id=c.EffectId
                                        AND e.OperationOriginId=c.Id AND f.AssignmentId=b.AssignmentId AND e.ItemId=b.RepairResourceId))
                                    OR (b.Kind='REPAIR_EXECUTION_FINISH' AND EXISTS(SELECT 1 FROM RepairExecutionFinishes e
                                        JOIN RepairFieldTaskBindings f ON f.Id=e.BindingId WHERE e.Id=c.EffectId
                                        AND e.OperationOriginId=c.Id AND f.AssignmentId=b.AssignmentId AND e.ItemId=b.RepairResourceId)))))
                            OR (i.DurableAck=1 AND EXISTS(SELECT 1 FROM OfflineOperationAdmissions a JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                                WHERE a.Id=i.AdmissionId AND b.Kind IN ('POINT_RECORD','POINT_SOURCE','POINT_ASSESSMENT','POINT_START','POINT_FINISH','POINT_SUBMISSION','POINT_INCIDENT','POINT_NORMAL_REFERRAL' ) AND JSON_VALUE(b.EnvelopeJson,'$.schemaVersion')='3') AND NOT EXISTS(
                                SELECT 1 FROM OfflineOperationAdmissions a JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                                JOIN FieldRepairPoints p ON p.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(b.EnvelopeJson,'$.point.pointId'))
                                WHERE a.Id=i.AdmissionId AND a.ProjectId=i.ProjectId AND b.ProjectId=i.ProjectId AND p.ProjectId=i.ProjectId
                                  AND p.ParentTaskId=b.TaskId AND p.ParentAssignmentId=b.AssignmentId AND p.CrewId=b.OriginalActorId
                                  AND b.EffectId=i.EffectId AND b.OriginId=i.OriginId AND b.RepairResourceId IS NULL
                                  AND ((b.Kind='POINT_RECORD' AND p.Id=b.OriginId AND p.Id=b.EffectId)
                                    OR (b.Kind='POINT_SOURCE' AND EXISTS(SELECT 1 FROM FieldDiscoveryEntries e
                                        WHERE e.Id=b.EffectId AND e.ProjectId=b.ProjectId AND e.ObservationId=p.Id
                                          AND e.OriginId=b.OriginId AND e.ActorId=b.OriginalActorId AND e.ContentHash=b.CorePayloadHash))
                                    OR EXISTS(SELECT 1 FROM FieldRepairPointEntries e WHERE e.Id=b.EffectId AND e.ProjectId=b.ProjectId AND e.PointId=p.Id
                                        AND e.OriginId=b.OriginId AND e.ActorId=b.OriginalActorId AND e.ContentHash=b.CorePayloadHash
                                        AND e.Kind=CASE b.Kind WHEN 'POINT_ASSESSMENT' THEN 'ASSESSMENT' WHEN 'POINT_START' THEN 'START'
                                          WHEN 'POINT_FINISH' THEN 'FINISH' WHEN 'POINT_SUBMISSION' THEN 'SUBMISSION' WHEN 'POINT_INCIDENT' THEN 'INCIDENT' END))))
                OR (i.DurableAck=1 AND EXISTS(SELECT 1 FROM OfflineOperationAdmissions a JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                 WHERE a.Id=i.AdmissionId AND JSON_VALUE(b.EnvelopeJson,'$.schemaVersion')='4') AND NOT EXISTS(
                 SELECT 1 FROM OfflineOperationAdmissions a JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                 JOIN FieldPolicyPointExecutions p ON p.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(b.EnvelopeJson,'$.point.pointId'))
                 WHERE a.Id=i.AdmissionId AND a.ProjectId=i.ProjectId AND b.ProjectId=i.ProjectId AND p.ProjectId=i.ProjectId
                  AND p.ParentTaskId=b.TaskId AND p.AssignmentId=b.AssignmentId AND p.CrewId=b.OriginalActorId
                  AND b.EffectId=i.EffectId AND b.OriginId=i.OriginId AND b.RepairResourceId IS NULL
                  AND ((b.Kind='POINT_RECORD' AND p.Id=b.OriginId AND p.Id=b.EffectId)
                   OR (b.Kind='POINT_SOURCE' AND EXISTS(SELECT 1 FROM FieldDiscoveryEntries e
                    WHERE e.Id=b.EffectId AND e.ProjectId=b.ProjectId AND e.ObservationId=p.Id
                     AND e.OriginId=b.OriginId AND e.ActorId=b.OriginalActorId AND e.ContentHash=b.CorePayloadHash))
                   OR EXISTS(SELECT 1 FROM FieldPolicyPointEntries e WHERE e.Id=b.EffectId AND e.ProjectId=b.ProjectId AND e.PointId=p.Id
                    AND e.OriginId=b.OriginId AND e.ActorId=b.OriginalActorId AND e.ContentHash=b.CorePayloadHash
                    AND e.Kind=CASE b.Kind WHEN 'POINT_ASSESSMENT' THEN 'ASSESSMENT' WHEN 'POINT_START' THEN 'START'
                      WHEN 'POINT_FINISH' THEN 'FINISH' WHEN 'POINT_SUBMISSION' THEN 'SUBMISSION'
                      WHEN 'POINT_INCIDENT' THEN 'INCIDENT' WHEN 'POINT_NORMAL_REFERRAL' THEN 'NORMAL_REFERRAL' END))))
                )
                                    THROW 51401, 'Offline retained source scope does not match.', 1;
                            END
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_OfflineOperationBindings_PointScope",
                table: "OfflineOperationBindings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OfflineOperationBindings_RepairScope",
                table: "OfflineOperationBindings");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OfflineOperationBindings_PointScope",
                table: "OfflineOperationBindings",
                sql: "([Kind] IN ('POINT_RECORD','POINT_SOURCE','POINT_ASSESSMENT','POINT_START','POINT_FINISH','POINT_SUBMISSION','POINT_INCIDENT','POINT_NORMAL_REFERRAL') AND (COALESCE(JSON_VALUE([EnvelopeJson],'$.schemaVersion'),'')='3' AND [Kind]<>'POINT_NORMAL_REFERRAL' OR COALESCE(JSON_VALUE([EnvelopeJson],'$.schemaVersion'),'')='4') AND TRY_CONVERT(uniqueidentifier,JSON_VALUE([EnvelopeJson],'$.point.pointId')) IS NOT NULL) OR ([Kind] NOT IN ('POINT_RECORD','POINT_SOURCE','POINT_ASSESSMENT','POINT_START','POINT_FINISH','POINT_SUBMISSION','POINT_INCIDENT','POINT_NORMAL_REFERRAL') AND JSON_VALUE([EnvelopeJson],'$.point.pointId') IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OfflineOperationBindings_RepairScope",
                table: "OfflineOperationBindings",
                sql: "([Kind] IN ('FIELD_ACCEPT','FIELD_START','FIELD_SUBMISSION') AND [RepairResourceId] IS NULL) OR ([Kind] IN ('REPAIR_ASSESSMENT','REPAIR_EXECUTION_START','REPAIR_EXECUTION_FINISH') AND [RepairResourceId] IS NOT NULL) OR ([Kind] IN ('POINT_RECORD','POINT_SOURCE','POINT_ASSESSMENT','POINT_START','POINT_FINISH','POINT_SUBMISSION','POINT_INCIDENT','POINT_NORMAL_REFERRAL') AND [RepairResourceId] IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS(SELECT 1 FROM dbo.OfflineOperationBindings WHERE JSON_VALUE(EnvelopeJson,'$.schemaVersion')='4') THROW 53429,'Retained signed policy-point bindings prevent destructive downgrade.',1;
                """);
            migrationBuilder.Sql("""
                            ALTER TRIGGER [TR_OfflineOperationResults_Scope] ON [OfflineOperationResults] AFTER INSERT AS
                            BEGIN
                                SET NOCOUNT ON;
                                IF EXISTS(SELECT 1 FROM inserted i WHERE NOT EXISTS(SELECT 1 FROM OfflineOperationAdmissions a JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                                WHERE a.Id=i.AdmissionId AND a.ProjectId=i.ProjectId AND a.BatchId=i.BatchId AND b.OriginId=i.OriginId
                                    AND (i.EffectId IS NULL OR i.EffectId=b.EffectId))
                            OR (i.DurableAck=1 AND NOT EXISTS(SELECT 1 FROM OfflineOperationAdmissions pa
                                JOIN OfflineOperationBindings pb ON pb.Id=pa.BindingId
                                WHERE pa.Id=i.AdmissionId AND pb.Kind IN ('POINT_RECORD','POINT_SOURCE','POINT_ASSESSMENT','POINT_START','POINT_FINISH','POINT_SUBMISSION','POINT_INCIDENT'))
                                AND NOT EXISTS(SELECT 1 FROM OfflineOperationAdmissions a
                                JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                                JOIN FieldInspectionOperationOrigins c ON c.ProjectId=b.ProjectId AND c.OriginId=b.OriginId
                                WHERE a.Id=i.AdmissionId AND c.Kind=b.Kind AND c.TaskId=b.TaskId AND c.EffectId=i.EffectId
                                    AND c.ContentHash=b.CorePayloadHash AND c.OriginalActorId=b.OriginalActorId
                                    AND ((b.Kind='FIELD_START' AND EXISTS(SELECT 1 FROM FieldTaskStartOrigins e WHERE e.Id=c.EffectId
                                        AND e.OperationOriginId=c.Id AND e.AssignmentId=b.AssignmentId))
                                    OR (b.Kind='FIELD_SUBMISSION' AND EXISTS(SELECT 1 FROM FieldInspectionSubmissions e WHERE e.Id=c.EffectId
                                        AND e.OperationOriginId=c.Id AND e.AssignmentId=b.AssignmentId))
                                    OR (b.Kind='FIELD_ACCEPT' AND EXISTS(SELECT 1 FROM FieldInspectionTaskEvents e WHERE e.Id=c.EffectId
                                        AND e.ProjectId=b.ProjectId AND e.TaskId=b.TaskId AND e.AssignmentId=b.AssignmentId
                                        AND e.ActorId=b.OriginalActorId AND e.Kind='ACCEPTED'))
                                    OR (b.Kind='REPAIR_ASSESSMENT' AND EXISTS(SELECT 1 FROM RepairMeasurementAssessments e WHERE e.Id=c.EffectId
                                        AND e.OperationOriginId=c.Id AND e.AssignmentId=b.AssignmentId AND e.ItemId=b.RepairResourceId))
                                    OR (b.Kind='REPAIR_EXECUTION_START' AND EXISTS(SELECT 1 FROM RepairExecutionStarts e
                                        JOIN RepairFieldTaskBindings f ON f.Id=e.BindingId WHERE e.Id=c.EffectId
                                        AND e.OperationOriginId=c.Id AND f.AssignmentId=b.AssignmentId AND e.ItemId=b.RepairResourceId))
                                    OR (b.Kind='REPAIR_EXECUTION_FINISH' AND EXISTS(SELECT 1 FROM RepairExecutionFinishes e
                                        JOIN RepairFieldTaskBindings f ON f.Id=e.BindingId WHERE e.Id=c.EffectId
                                        AND e.OperationOriginId=c.Id AND f.AssignmentId=b.AssignmentId AND e.ItemId=b.RepairResourceId)))))
                            OR (i.DurableAck=1 AND EXISTS(SELECT 1 FROM OfflineOperationAdmissions a JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                                WHERE a.Id=i.AdmissionId AND b.Kind IN ('POINT_RECORD','POINT_SOURCE','POINT_ASSESSMENT','POINT_START','POINT_FINISH','POINT_SUBMISSION','POINT_INCIDENT')) AND NOT EXISTS(
                                SELECT 1 FROM OfflineOperationAdmissions a JOIN OfflineOperationBindings b ON b.Id=a.BindingId
                                JOIN FieldRepairPoints p ON p.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(b.EnvelopeJson,'$.point.pointId'))
                                WHERE a.Id=i.AdmissionId AND a.ProjectId=i.ProjectId AND b.ProjectId=i.ProjectId AND p.ProjectId=i.ProjectId
                                  AND p.ParentTaskId=b.TaskId AND p.ParentAssignmentId=b.AssignmentId AND p.CrewId=b.OriginalActorId
                                  AND b.EffectId=i.EffectId AND b.OriginId=i.OriginId AND b.RepairResourceId IS NULL
                                  AND ((b.Kind='POINT_RECORD' AND p.Id=b.OriginId AND p.Id=b.EffectId)
                                    OR (b.Kind='POINT_SOURCE' AND EXISTS(SELECT 1 FROM FieldDiscoveryEntries e
                                        WHERE e.Id=b.EffectId AND e.ProjectId=b.ProjectId AND e.ObservationId=p.Id
                                          AND e.OriginId=b.OriginId AND e.ActorId=b.OriginalActorId AND e.ContentHash=b.CorePayloadHash))
                                    OR EXISTS(SELECT 1 FROM FieldRepairPointEntries e WHERE e.Id=b.EffectId AND e.ProjectId=b.ProjectId AND e.PointId=p.Id
                                        AND e.OriginId=b.OriginId AND e.ActorId=b.OriginalActorId AND e.ContentHash=b.CorePayloadHash
                                        AND e.Kind=CASE b.Kind WHEN 'POINT_ASSESSMENT' THEN 'ASSESSMENT' WHEN 'POINT_START' THEN 'START'
                                          WHEN 'POINT_FINISH' THEN 'FINISH' WHEN 'POINT_SUBMISSION' THEN 'SUBMISSION' WHEN 'POINT_INCIDENT' THEN 'INCIDENT' END)))))
                                    THROW 51401, 'Offline retained source scope does not match.', 1;
                            END
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_OfflineOperationBindings_PointScope",
                table: "OfflineOperationBindings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OfflineOperationBindings_RepairScope",
                table: "OfflineOperationBindings");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OfflineOperationBindings_PointScope",
                table: "OfflineOperationBindings",
                sql: "([Kind] IN ('POINT_RECORD','POINT_SOURCE','POINT_ASSESSMENT','POINT_START','POINT_FINISH','POINT_SUBMISSION','POINT_INCIDENT') AND COALESCE(JSON_VALUE([EnvelopeJson],'$.schemaVersion'),'')='3' AND TRY_CONVERT(uniqueidentifier,JSON_VALUE([EnvelopeJson],'$.point.pointId')) IS NOT NULL) OR ([Kind] NOT IN ('POINT_RECORD','POINT_SOURCE','POINT_ASSESSMENT','POINT_START','POINT_FINISH','POINT_SUBMISSION','POINT_INCIDENT') AND JSON_VALUE([EnvelopeJson],'$.point.pointId') IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OfflineOperationBindings_RepairScope",
                table: "OfflineOperationBindings",
                sql: "([Kind] IN ('FIELD_ACCEPT','FIELD_START','FIELD_SUBMISSION') AND [RepairResourceId] IS NULL) OR ([Kind] IN ('REPAIR_ASSESSMENT','REPAIR_EXECUTION_START','REPAIR_EXECUTION_FINISH') AND [RepairResourceId] IS NOT NULL) OR ([Kind] IN ('POINT_RECORD','POINT_SOURCE','POINT_ASSESSMENT','POINT_START','POINT_FINISH','POINT_SUBMISSION','POINT_INCIDENT') AND [RepairResourceId] IS NULL)");
        }
    }
}
