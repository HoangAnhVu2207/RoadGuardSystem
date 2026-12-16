using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Seeding;

namespace RoadGuardSystem.Seeder;

internal static class LocalB5Bootstrap
{
    internal static async Task<int> RunAsync(Func<string, string?> env, CancellationToken ct)
    {
        var stage = "private configuration";
        try
        {
            if (env(Program.DevelopmentProfileEnvVarName) != "Development" ||
                !ushort.TryParse(env("RG_B5_LOCAL_SQL_PORT"), out var port) || port == 0 ||
                string.IsNullOrWhiteSpace(env("RG_B5_LOCAL_SQL_PASSWORD")) ||
                string.IsNullOrWhiteSpace(env(Program.PasswordEnvVarName))) return 1;
            var accounts = JsonSerializer.Deserialize<Dictionary<string, string[]>>(env("RG_B5_LOCAL_ROSTER") ?? "")!;
            var target = new SqlConnectionStringBuilder
            {
                DataSource = $"127.0.0.1,{port}",
                InitialCatalog = LocalAccountRoster.DatabaseName,
                UserID = "sa",
                Password = env("RG_B5_LOCAL_SQL_PASSWORD"),
                TrustServerCertificate = true
            };
            var options = new DbContextOptionsBuilder<RoadGuardDbContext>()
                .UseSqlServer(target.ConnectionString, sql => sql.UseNetTopologySuite()).Options;
            await using var db = new RoadGuardDbContext(options);
            stage = "local EF migrations";
            await db.Database.MigrateAsync(ct);
            stage = "isolated RC4 schema";
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                var existing = await db.Database.SqlQueryRaw<int>("""
                    SELECT COUNT(*) AS [Value] FROM sys.tables WHERE schema_id = SCHEMA_ID('dbo')
                    AND name IN ('ProjectFastTrackPolicyHeads','CrewTaskRoutes','CrewTasks','CrewTaskResults',
                       'CrewTaskCaptureSources','ReporterVerificationPoints','NormalRepairPackages',
                       'NormalRepairWithdrawals','NormalRepairRecurrences')
                    """).SingleAsync(ct);
                if (existing == 0)
                {
                    foreach (var part in new[] { "B1.schema", "B2.routes", "B2.schema", "B3.schema",
                                 "B3.captures", "B4.schema", "B5.schema" })
                    {
                        stage = part;
                        var file = Path.Combine("planning", "development", $"RC4-BE-{part}.sql");
                        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(file, ct), ct);
                    }
                }
                else if (existing != 9) throw new InvalidOperationException("Partial schema.");
                await tx.CommitAsync(ct);
            }
            stage = "local roster";
            await LocalAccountRoster.SeedAsync(db, accounts, env(Program.PasswordEnvVarName)!, ct);
            db.ChangeTracker.Clear();
            stage = "account verification";
            await LocalAccountRoster.SeedAsync(db, accounts, env(Program.PasswordEnvVarName)!, ct);
            var users = await db.Users.AsNoTracking().ToArrayAsync(ct);
            var tasks = await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM dbo.CrewTasks").SingleAsync(ct);
            Console.WriteLine($"Local users verified: {users.Length}. Roles: {users.Select(u => u.RoleCode).Distinct().Count()}. " +
                $"Classes: {await db.DefectTypes.CountAsync(ct)}. Projects: {await db.Projects.CountAsync(ct)}. " +
                $"Tasks: {tasks}. Defects: {await db.Defects.CountAsync(ct)}.");
            return 0;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            var number = error is SqlException sql ? sql.Number : 0;
            Console.Error.WriteLine($"Local bootstrap stopped at {stage} ({error.GetType().Name}, SQL {number}).");
            return 1;
        }
    }
}
