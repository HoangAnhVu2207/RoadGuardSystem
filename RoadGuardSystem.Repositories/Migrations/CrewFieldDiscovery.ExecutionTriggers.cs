namespace RoadGuardSystem.cRepositories.Migrations;

public partial class CrewFieldDiscovery
{
    // Keep these guards when rolling the application back while retaining the migrated database.
    private const string FieldDiscoveryFieldStartTrigger = """
        CREATE OR ALTER TRIGGER [TR_FieldTaskStartOrigins_DiscoveryOnline] ON [dbo].[FieldTaskStartOrigins]
        AFTER INSERT AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM inserted i
                JOIN [dbo].[FieldInspectionTasks] task ON task.[Id]=i.[TaskId]
                JOIN [dbo].[FieldDiscoveries] discovery ON discovery.[Id]=task.[FieldDiscoveryId]
                    AND discovery.[ProjectId]=i.[ProjectId] AND discovery.[RepairItemId]=task.[RepairItemId]
                WHERE i.[TimeProvenance]<>'SERVER_ONLINE' OR i.[VerifiedOriginalAt] IS NULL
                    OR i.[VerifiedOriginalAt]<>i.[ServerReceivedAt])
                THROW 51136, 'Field discovery first start must be recorded online.', 1;
        END
        """;

    private const string FieldDiscoveryRepairStartTrigger = """
        CREATE OR ALTER TRIGGER [TR_RepairExecutionStarts_DiscoveryAdmission] ON [dbo].[RepairExecutionStarts]
        AFTER INSERT AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM inserted i
                JOIN [dbo].[FieldDiscoveries] discovery ON discovery.[RepairItemId]=i.[ItemId]
                WHERE NOT EXISTS (SELECT 1 FROM [dbo].[FieldDiscoveryGrants] grant_row
                    JOIN [dbo].[RepairFieldTaskBindings] binding ON binding.[Id]=i.[BindingId]
                    JOIN [dbo].[FieldInspectionTasks] task ON task.[Id]=binding.[TaskId]
                    CROSS APPLY (VALUES(CASE WHEN ISJSON(i.[AuthorityFactsJson])=1
                        THEN i.[AuthorityFactsJson] ELSE N'{}' END)) authority([Facts])
                    WHERE grant_row.[Id]=discovery.[GrantId] AND grant_row.[ProjectId]=i.[ProjectId]
                        AND grant_row.[ParentTaskId]=discovery.[ParentTaskId]
                        AND grant_row.[ParentAssignmentId]=discovery.[ParentAssignmentId]
                        AND grant_row.[PolicyRevisionId]=binding.[PolicyRevisionId]
                        AND grant_row.[CrewId]=discovery.[CrewId] AND grant_row.[CrewId]=i.[OriginalActorId]
                        AND task.[FieldDiscoveryId]=discovery.[Id] AND discovery.[State]='FAST_TRACK_READY'
                        AND discovery.[ProjectId]=i.[ProjectId]
                        AND grant_row.[RevokedAt] IS NULL
                        AND grant_row.[StartsAt]<=i.[ServerReceivedAt] AND i.[ServerReceivedAt]<grant_row.[EndsAt]
                        AND i.[TimeProvenance]=1 AND i.[VerifiedOriginalAt]=i.[ServerReceivedAt]
                        AND JSON_VALUE(authority.[Facts], '$.admission')='DIRECT_CURRENT_CREW'
                        AND TRY_CONVERT(uniqueidentifier, JSON_VALUE(authority.[Facts], '$.fieldDiscoveryId'))=discovery.[Id]
                        AND TRY_CONVERT(uniqueidentifier, JSON_VALUE(authority.[Facts], '$.fieldDiscoveryGrantId'))=grant_row.[Id]))
                THROW 51136, 'Field discovery execution requires a current online grant admission.', 1;
        END
        """;

    private const string DropFieldDiscoveryStartTriggers = """
        DROP TRIGGER IF EXISTS [dbo].[TR_FieldTaskStartOrigins_DiscoveryOnline];
        DROP TRIGGER IF EXISTS [dbo].[TR_RepairExecutionStarts_DiscoveryAdmission];
        """;
}
