using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Files;
using Xunit;

namespace RoadGuardSystem.ApiTests.Files;

public sealed class OfflineUploadAttemptMigrationTests
{
    [Fact]
    public async Task UpgradePreservesLegacySessionAndAllowsLegacyReadsAndWritesBeforeActivation()
    {
        await using var sql = new AuthenticationSqlServerFixture();
        await sql.InitializeAtMigrationAsync("20261210113525_SurveyPlanParallelActiveScopes");
        var owner = await sql.CreateUserAsync("upgrade-upload", "Current1!", UserRoleCode.RepairCrew);
        await using var db = sql.CreateDbContext();
        var (file, upload) = await InsertLegacySession();

        await db.Database.MigrateAsync();
        var migrated = await db.UploadSessions.AsNoTracking().SingleAsync(row => row.Id == upload);
        Assert.Equal(file, migrated.FileId);
        Assert.Null(migrated.SupersededByUploadId);
        Assert.Equal(UploadSession.RestartRequiredFailureCode, migrated.FailureCode);
        Assert.False(db.Database.HasPendingModelChanges());

        // The previous release omits the new column when writing and expects one upload per file.
        var (oldWriterFile, oldWriterUpload) = await InsertLegacySession();
        Assert.Equal(oldWriterUpload, await db.Database.SqlQuery<Guid>(
            $"SELECT [Id] AS [Value] FROM [UploadSessions] WHERE [FileId]={oldWriterFile}").SingleAsync());
        Assert.Equal(upload, await db.Database.SqlQuery<Guid>(
            $"SELECT [Id] AS [Value] FROM [UploadSessions] WHERE [FileId]={file}").SingleAsync());

        async Task<(Guid FileId, Guid UploadId)> InsertLegacySession()
        {
            var fileId = Guid.NewGuid();
            var uploadId = Guid.NewGuid();
            var key = $"uploads/{fileId:N}";
            var checksum = new string('a', 64);
            var now = DateTimeOffset.UtcNow;
            db.Files.Add(StoredFile.Create(fileId, key, "before.png", "image/png", 32, checksum, owner.Id, now, null));
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO UploadSessions (Id,FileId,OwnerUserId,ObjectKey,Purpose,MediaType,ExpectedSizeBytes,
                    ExpectedChecksumSha256,PartSizeBytes,ExpiresAt,Status,FailureCode,MultipartPhase,MultipartFence)
                VALUES ({uploadId},{fileId},{owner.Id},{key},'BEFORE','image/png',32,{checksum},8388608,
                    {now.AddHours(1)},5,'multipart_restart_required','TERMINAL',{Guid.NewGuid()})
                """);
            return (fileId, uploadId);
        }
    }
}
