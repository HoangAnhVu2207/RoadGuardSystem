using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace RoadGuardSystem.Repositories.Seeding.Sandbox;

public static class SandboxSeedGuard
{
    public static async Task ValidateTargetAsync(RoadGuardDbContext db, SandboxSeedTarget target, CancellationToken ct = default)
    {
        var connection = new SqlConnectionStringBuilder(db.Database.GetConnectionString());
        var session = target.Mode == "Session" && connection.DataSource == "sql" &&
            target.DatabaseName == $"RoadGuard_FE_{target.OwnerId:N}";
        var test = target.Mode == "Test" && Regex.IsMatch(connection.DataSource, @"^(127\.0\.0\.1|localhost),[0-9]{1,5}$") &&
            Regex.IsMatch(target.DatabaseName, @"^RoadGuard_(Test|ApiTest)_[a-f0-9]{32}$");
        if ((!session && !test) || target.OwnerId == Guid.Empty || connection.InitialCatalog != target.DatabaseName ||
            !Regex.IsMatch(target.ExpectedContainerId, "^[a-f0-9]{64}$") || string.IsNullOrWhiteSpace(target.ExpectedServer))
            throw new InvalidOperationException("TargetRejected");
        var server = await ScalarAsync(db, "SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'));", ct);
        var name = await ScalarAsync(db, "SELECT DB_NAME();", ct);
        var owner = await ScalarAsync(db, "SELECT CONVERT(nvarchar(128),value) FROM sys.extended_properties WHERE class=0 AND name=N'RoadGuardSandboxOwner';", ct);
        if (server != target.ExpectedServer || name != target.DatabaseName || !Guid.TryParse(owner, out var parsed) || parsed != target.OwnerId)
            throw new InvalidOperationException("TargetRejected");
    }

    public static async Task<SandboxSchemaFacts> ReadSchemaAsync(RoadGuardDbContext db, CancellationToken ct = default)
    {
        var tables = db.Model.GetRelationalModel().Tables.Select(t => (t.Schema ?? "dbo") + "." + t.Name).Order(StringComparer.Ordinal).ToArray();
        var actual = await ScalarAsync(db, "SELECT STRING_AGG(CONVERT(nvarchar(max),s.name+'.'+t.name),N'|') WITHIN GROUP(ORDER BY s.name,t.name) FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id WHERE t.name<>N'__EFMigrationsHistory';", ct);
        var physical = (actual ?? "").Split('|').Order(StringComparer.Ordinal).ToArray();
        // The signed sandbox baseline predates the optional B4 script. Only accept its exact
        // pre-B4 shape when the entire extension is absent. Never ignore extra or partial tables.
        string[] extension = ["dbo.ReporterVerificationPoints", "dbo.ReporterFieldSources",
            "dbo.PointDefectLinks", "dbo.ReporterSupplementRequests", "dbo.CaseFieldConclusionEvidence"];
        // CaseFieldConclusionEvidence is written with SQL and has no EF entity.
        tables = physical.Intersect(extension).Any()
            ? tables.Union(extension).Order(StringComparer.Ordinal).ToArray()
            : tables.Except(extension).ToArray();
        if (!tables.SequenceEqual(physical)) throw new InvalidOperationException("SchemaMismatch");
        var migrations = (await db.Database.GetAppliedMigrationsAsync(ct)).ToArray();
        if (!(db.Database.GetMigrations()).SequenceEqual(migrations)) throw new InvalidOperationException("SchemaMismatch");
        return new(tables, migrations, await StructureSignatureAsync(db, r4: false, ct));
    }

    internal static async Task ValidateHandoffAccessAsync(RoadGuardDbContext db, CancellationToken ct)
    {
        // Take the same lock used by the team's SQL installer before probing its receipt.
        var locked = await ScalarAsync(db, """
            DECLARE @r int;
            EXEC @r=sys.sp_getapplock @Resource=N'RoadGuardR4TeamSchema', @LockMode=N'Shared',
                 @LockOwner=N'Transaction', @LockTimeout=30000;
            SELECT @r;
            """, ct);
        if (!int.TryParse(locked, out var code) || code < 0) throw new InvalidOperationException("LockTimeout");
        var authorized = await ScalarAsync(db, """
            SELECT CASE WHEN USER_NAME() = N'dbo'
                AND NOT EXISTS (
                    SELECT 1 FROM sys.database_permissions WHERE class=0
                    AND NOT (state='G' AND (
                        (grantee_principal_id IN (1,3,4) AND permission_name=N'CONNECT')
                        OR (grantee_principal_id=0 AND permission_name IN
                            (N'VIEW ANY COLUMN ENCRYPTION KEY DEFINITION',N'VIEW ANY COLUMN MASTER KEY DEFINITION'))
                    )))
                AND NOT EXISTS (SELECT 1 FROM sys.database_permissions WHERE class IN (1,3) AND major_id > 0)
                AND NOT EXISTS (SELECT 1 FROM sys.database_role_members WHERE member_principal_id > 4)
                THEN 1 ELSE 0 END
            """, ct);
        if (authorized != "1") throw new InvalidOperationException("TargetRejected");
    }

    // Only the local handoff may replay this post-seed installation. The caller has already
    // verified the original seed marker, including catalog and credential digests, under lock.
    internal static async Task<bool> ValidateInstalledR4Async(RoadGuardDbContext db, SandboxSchemaFacts baseline, CancellationToken ct)
    {
        if (await ScalarAsync(db, "SELECT OBJECT_ID(N'dbo.RoadGuardR4TeamSchema',N'U')", ct) is null)
            return false;
        if (await ScalarAsync(db, "SELECT COUNT_BIG(*) FROM dbo.RoadGuardR4TeamSchema WITH (HOLDLOCK)", ct) != "1")
            throw new InvalidOperationException("SchemaMismatch: R4 installation receipt");
        var migrations = await db.Database.GetAppliedMigrationsAsync(ct);
        if (!baseline.Migrations.SequenceEqual(migrations) || !baseline.Migrations.SequenceEqual(db.Database.GetMigrations()))
            throw new InvalidOperationException("SchemaMismatch: migration catalog");
        var signature = await StructureSignatureAsync(db, r4: true, ct);
        // Pinned by HandoffRestartTests using the eight RC4-BE scripts and the team's
        // installation receipt, before and after applying RC4-WEB-PM-06.schema.sql.
        const string r4 = "29380F81D73E15CA6DF73F324EAD0253018608F71AE64AB9C41120824F36B2B4";
        const string webPm06 = "B720813752006D71CE674AA361D4FC87F2C74F6274394B0FBA6BC52B412E42AD";
        // B6.1 adds the four nullable mission timestamps. Older local installations remain valid.
        const string r4B61 = "D4931AC7D767B8BA63016FD46FFBF5C4F674FD9BFB7E36970758B3770A22B1AC";
        const string webPm06B61 = "20ADC65FC26A27216C71E3B63BB705A85945D3D37B673D9C0EB49C7F29CC53B6";
        if (signature is not (r4 or webPm06 or r4B61 or webPm06B61))
            throw new InvalidOperationException($"SchemaMismatch: R4 structure signature {signature}");
        return true;
    }

    private static async Task<string> StructureSignatureAsync(RoadGuardDbContext db, bool r4, CancellationToken ct)
    {
        // B4 and B6 have unnamed keys and constraints. SQL Server generates different
        // names for each database. Keep explicit names and order generated keys by shape.
        var structure = await ScalarAsync(db, (r4 ? "DECLARE @r4 bit=1;" : "DECLARE @r4 bit=0;") + """
SELECT (SELECT s.name AS [schema],t.name AS [table],
 (SELECT c.name,ty.name AS [type],c.max_length,c.precision,c.scale,c.is_nullable,c.is_identity,c.is_computed,
    CASE WHEN @r4=1 THEN c.collation_name END AS collation_name,
    dc.definition AS [default],cc.definition AS computed
  FROM sys.columns c JOIN sys.types ty ON c.user_type_id=ty.user_type_id
  LEFT JOIN sys.default_constraints dc ON c.default_object_id=dc.object_id
  LEFT JOIN sys.computed_columns cc ON cc.object_id=c.object_id AND cc.column_id=c.column_id
  WHERE c.object_id=t.object_id ORDER BY c.column_id FOR JSON PATH) AS columns,
 (SELECT CASE WHEN @r4=1 AND k.is_system_named=1 THEN NULL ELSE i.name END AS name,
   i.is_unique,i.is_primary_key,i.filter_definition,CASE WHEN @r4=1 THEN i.is_disabled END AS is_disabled,
   (SELECT c.name,ic.key_ordinal,ic.is_descending_key,ic.is_included_column FROM sys.index_columns ic
    JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
    WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id ORDER BY ic.index_column_id FOR JSON PATH) AS columns
  FROM sys.indexes i LEFT JOIN sys.key_constraints k ON k.parent_object_id=i.object_id AND k.unique_index_id=i.index_id
  WHERE i.object_id=t.object_id AND i.index_id>0 ORDER BY i.name FOR JSON PATH) AS indexes,
 (SELECT CASE WHEN @r4=1 AND is_system_named=1 THEN NULL ELSE name END AS name,definition,is_disabled,is_not_trusted
  FROM sys.check_constraints WHERE parent_object_id=t.object_id
  ORDER BY CASE WHEN @r4=1 AND is_system_named=1 THEN NULL ELSE name END,definition FOR JSON PATH) AS checks,
 (SELECT CASE WHEN @r4=1 AND fk.is_system_named=1 THEN NULL ELSE fk.name END AS name,
  rs.name AS target_schema,rt.name AS target_table,fk.delete_referential_action,fk.update_referential_action,fk.is_disabled,fk.is_not_trusted,
  (SELECT pc.name AS source_column,rc.name AS target_column FROM sys.foreign_key_columns fc
   JOIN sys.columns pc ON pc.object_id=fc.parent_object_id AND pc.column_id=fc.parent_column_id
   JOIN sys.columns rc ON rc.object_id=fc.referenced_object_id AND rc.column_id=fc.referenced_column_id
   WHERE fc.constraint_object_id=fk.object_id ORDER BY fc.constraint_column_id FOR JSON PATH) AS columns
  FROM sys.foreign_keys fk JOIN sys.tables rt ON rt.object_id=fk.referenced_object_id JOIN sys.schemas rs ON rs.schema_id=rt.schema_id
  WHERE fk.parent_object_id=t.object_id
  ORDER BY CASE WHEN @r4=1 AND fk.is_system_named=1 THEN NULL ELSE fk.name END,rs.name,rt.name,
    (SELECT MIN(fc.parent_column_id) FROM sys.foreign_key_columns fc WHERE fc.constraint_object_id=fk.object_id)
  FOR JSON PATH) AS foreign_keys,
 CASE WHEN @r4=1 THEN (SELECT tr.name,tr.is_disabled,REPLACE(OBJECT_DEFINITION(tr.object_id),CHAR(13),'') AS body
  FROM sys.triggers tr WHERE tr.parent_id=t.object_id ORDER BY tr.name FOR JSON PATH) END AS triggers
 FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id WHERE @r4=1 OR t.name<>N'__EFMigrationsHistory' ORDER BY s.name,t.name FOR JSON PATH);
""", ct);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(structure ?? "")));
    }

    internal static async Task<string?> ScalarAsync(RoadGuardDbContext db, string sql, CancellationToken ct)
    {
        if (db.Database.GetDbConnection().State != ConnectionState.Open) await db.Database.OpenConnectionAsync(ct);
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql; cmd.CommandTimeout = 60;
        cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        var value = await cmd.ExecuteScalarAsync(ct);
        return value is null or DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }
}
