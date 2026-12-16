using System.Data;
using System.Net.Mail;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Identity;

namespace RoadGuardSystem.Repositories.Seeding;

// Explicit local bootstrap only. No production registration or changes to login/password policies.
public static class LocalAccountRoster
{
    public const string DatabaseName = "RoadGuard_Anh_B5_Local";

    public static async Task SeedAsync(RoadGuardDbContext db, Dictionary<string, string[]> roster,
        string password, CancellationToken ct = default)
    {
        var target = new SqlConnectionStringBuilder(db.Database.GetConnectionString());
        if (!(target.DataSource.StartsWith("127.0.0.1,", StringComparison.Ordinal) ||
              target.DataSource.StartsWith("localhost,", StringComparison.OrdinalIgnoreCase)) ||
            !(target.InitialCatalog == DatabaseName || target.InitialCatalog.StartsWith("RoadGuard_ApiTest_", StringComparison.Ordinal)))
            throw new InvalidOperationException("Local roster requires an isolated loopback database.");
        if (string.IsNullOrEmpty(password) || password.Length < 10 || !password.Any(char.IsDigit) ||
            !password.Any(char.IsLower) || !password.Any(char.IsUpper) || password.All(char.IsLetterOrDigit))
            throw new ArgumentException("Local password does not meet the test profile.");
        var codes = IdentityRoleSeedStep.CanonicalRoles.Select(r => r.Code).ToHashSet(StringComparer.Ordinal);
        if (!codes.SetEquals(roster.Keys) || roster.Values.Any(x => x is not { Length: 2 }))
            throw new ArgumentException("Expected exactly two users in each of the five roles.");
        var entries = roster.SelectMany(r => r.Value.Select(email =>
            (Email: email, Role: UserRoleCodeExtensions.FromDbCode(r.Key)))).ToArray();
        if (entries.Any(x => !MailAddress.TryCreate(x.Email, out var mail) || mail.Address != x.Email ||
                             x.Email.Length > 100) ||
            entries.Select(x => x.Email).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Length)
            throw new ArgumentException("Invalid or duplicate roster email.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var existing = await db.Users.AsNoTracking().ToListAsync(ct);
        var hasher = new PasswordHasher<ApplicationUser>();
        if (existing.Count != 0)
        {
            if (existing.Count != entries.Length || existing.Any(u => u.Status != UserStatus.Active ||
                !entries.Any(x => x.Email == u.Email && x.Role == u.RoleCode) || u.PasswordHash is null ||
                hasher.VerifyHashedPassword(u, u.PasswordHash, password) == PasswordVerificationResult.Failed))
                throw new InvalidOperationException("Existing account differs. No account or password was changed.");
        }
        else
        {
            if (await db.Projects.AnyAsync(ct) || await db.Defects.AnyAsync(ct))
                throw new InvalidOperationException("A fresh local database is required.");
            await new IdentityRoleSeedStep().SeedAsync(db, ct);
            var known = await db.DefectTypes.Select(x => x.Code).ToListAsync(ct);
            db.DefectTypes.AddRange(FixedDefectCatalog.Codes.Except(known).Select(code => DefectType.Create(code, code)));
            foreach (var (email, role) in entries)
            {
                var user = new ApplicationUser
                {
                    Id = Guid.NewGuid(),
                    UserName = email,
                    NormalizedUserName = email.ToUpperInvariant(),
                    DisplayName = email.Split('@')[0],
                    Email = email,
                    NormalizedEmail = email.ToUpperInvariant(),
                    RoleCode = role,
                    Status = UserStatus.Active,
                    MustChangePassword = false,
                    EmailConfirmed = true,
                    SecurityStamp = Guid.NewGuid().ToString("N"),
                    CreatedAt = DateTimeOffset.UtcNow
                };
                user.PasswordHash = hasher.HashPassword(user, password);
                db.Users.Add(user);
            }
            await db.SaveChangesAsync(ct);
        }
        var types = await db.DefectTypes.AsNoTracking().ToListAsync(ct);
        if (types.Count != FixedDefectCatalog.Codes.Count || types.Any(t => !t.IsActive || !FixedDefectCatalog.Contains(t.Code)) ||
            await db.Roles.CountAsync(r => r.IsActive, ct) != codes.Count)
            throw new InvalidOperationException("Unexpected reference data.");
        await tx.CommitAsync(ct);
    }
}
