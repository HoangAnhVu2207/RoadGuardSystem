using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.Repositories;

namespace RoadGuardSystem.TestFixtures;

internal static class FixedDefectCatalogFixture
{
    internal static async Task SeedAsync(RoadGuardDbContext db)
    {
        string[] codes = ["ALLIGATOR_CRACK", "LONGITUDINAL_CRACK", "OBLIQUE_CRACK", "POTHOLE", "REPAIR_PATCH", "TRANSVERSE_CRACK"];
        var existing = await db.DefectTypes.AsNoTracking().Select(type => type.Code).ToArrayAsync();
        db.DefectTypes.AddRange(codes.Except(existing, StringComparer.Ordinal).Select(code => DefectType.Create(code, code)));
        await db.SaveChangesAsync();
    }
}
