using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RoadGuardSystem.cRepositories.Migrations
{
    /// <inheritdoc />
    public partial class LegacySlabSnapshotCompatibility : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(Patch(upgrade: true));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.FieldInspectionTasks task
                    JOIN dbo.PavementLayoutRevisions layout ON layout.Id=task.LayoutRevisionId
                    WHERE task.LifecycleVersion=2 AND task.SlabId IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM OPENJSON(layout.SnapshotJson,'$.slabs') WITH ([Key] nvarchar(160) '$.key') slab
                        WHERE slab.[Key]=task.SlabId))
                    THROW 53282, 'Cannot downgrade slab snapshot compatibility while FIELD history requires it. Use forward recovery.', 1;
                """);
            migrationBuilder.Sql(Patch(upgrade: false));
        }

        // Patch only the reader expression in the installed trigger. All source, authority,
        // write-once and geometry guards remain byte-for-byte intact. Never rewrite snapshots.
        private const string Original = "CROSS APPLY OPENJSON(layout.[SnapshotJson],'$.slabs') WITH ([Key] nvarchar(160) '$.key') slab";
        private const string Compatible = """
            CROSS APPLY OPENJSON(COALESCE(JSON_QUERY(layout.[SnapshotJson],'$.slabs'),JSON_QUERY(layout.[SnapshotJson],'$.Slabs')))
                WITH ([CamelKey] nvarchar(160) '$.key', [PascalKey] nvarchar(160) '$.Key') parsedSlab
            CROSS APPLY (SELECT COALESCE(parsedSlab.[CamelKey],parsedSlab.[PascalKey]) AS [Key]
                WHERE (JSON_QUERY(layout.[SnapshotJson],'$.slabs') IS NULL OR JSON_QUERY(layout.[SnapshotJson],'$.Slabs') IS NULL)
                AND (parsedSlab.[CamelKey] IS NULL OR parsedSlab.[PascalKey] IS NULL OR parsedSlab.[CamelKey]=parsedSlab.[PascalKey])) slab
            """;

        private static string Patch(bool upgrade)
        {
            static string Literal(string value) => "N'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
            return $$"""
                DECLARE @definition nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID(N'dbo.TR_FieldInspectionTasks_H3Scope',N'TR'));
                DECLARE @before nvarchar(max)={{Literal(upgrade ? Original : Compatible)}};
                DECLARE @after nvarchar(max)={{Literal(upgrade ? Compatible : Original)}};
                IF @definition IS NULL OR CHARINDEX(@before,@definition)=0
                    THROW 53283, 'Unrecognized FIELD scope trigger; compatibility migration stopped without changing guards.', 1;
                SET @definition=REPLACE(@definition,@before,@after);
                -- SQL Server stores CREATE OR ALTER with provider-dependent whitespace.
                DECLARE @triggerKeyword int=CHARINDEX(N'TRIGGER',UPPER(@definition));
                IF @triggerKeyword=0
                    THROW 53283, 'Unrecognized FIELD trigger header; migration stopped.', 1;
                SET @definition=N'CREATE OR ALTER '+SUBSTRING(@definition,@triggerKeyword,LEN(@definition));
                EXEC sys.sp_executesql @definition;
                """;
        }
    }
}
