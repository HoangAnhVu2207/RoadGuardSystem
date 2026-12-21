using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using RoadGuardSystem.Repositories;
using Xunit;

namespace RoadGuardSystem.UnitTests.Repairs;

public sealed class UnifiedFlowModelTests
{
    [Fact]
    public void SnapshotMatchesActualModelIncludingRestrictiveOwnedForeignKeys()
    {
        using var db = new RoadGuardDbContext(new DbContextOptionsBuilder<RoadGuardDbContext>()
            .UseSqlServer("Server=localhost,1;Database=Unused_ModelOnly;Integrated Security=True;Connect Timeout=1",
                options => options.UseNetTopologySuite()).Options);
        var differences = db.GetService<IMigrationsModelDiffer>().GetDifferences(
            db.GetService<IModelRuntimeInitializer>().Initialize(db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model, true).GetRelationalModel(),
            db.GetService<IDesignTimeModel>().Model.GetRelationalModel());
        Assert.True(differences.Count == 0, string.Join(Environment.NewLine,
            differences.Select(x => x.GetType().Name + ":" + JsonSerializer.Serialize(x, x.GetType()))));
    }
}
