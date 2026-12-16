using RoadGuardSystem.BusinessObjects.Projects;
using Xunit;

namespace RoadGuardSystem.UnitTests.Projects;

public sealed class ProjectRouteBuilderTests
{
    private static readonly DateTimeOffset Warranty = new(2030, 12, 31, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public void UniquePathReversesSourceAndMovesWidthBreaksIntoRouteChainage()
    {
        var first = Source([(0, 0), (2600, 0)], [0m, 2600m], [new(0, 2600, 3)]);
        var second = Source([(9000, 0), (3400, 0), (2600, 0)], [0m, 5600m, 6400m],
            [new(0, 5600, 5), new(5600, 6400, 4)]) with
        { WarrantyEndsAt = Warranty.AddDays(-1) };

        var result = Assert.IsType<ProjectRouteLayout>(ProjectRouteBuilder.FindUniqueFullPath([second, first]));
        Assert.Equal(new[] { first.RoadSectionId, second.RoadSectionId }, result.Sections.Select(section => section.Source.RoadSectionId));
        Assert.False(result.Sections[0].ReverseSection);
        Assert.True(result.Sections[1].ReverseSection);
        Assert.Equal(new ProjectRouteWidth[] { new(0, 2600, 3), new(2600, 3400, 4), new(3400, 9000, 5) },
            result.Sections.SelectMany(section => section.Widths));
        Assert.Equal(new[] { 0m, 2600m, 3400m, 9000m }, result.Vertices.Select(vertex => vertex.MeasureM));
        Assert.Equal(new[] { 105d, 105.026, 105.034, 105.09 }, result.Vertices.Select(vertex => vertex.Longitude));
        Assert.Equal(Warranty.AddDays(-1), result.Sections[1].Source.WarrantyEndsAt);
    }

    [Fact]
    public void BranchOrGapRequiresAnExplicitContinuousSelection()
    {
        var stem = Source([(0, 0), (100, 0)], [0m, 100m], [new(0, 100, 3)]);
        var main = Source([(100, 0), (200, 0)], [0m, 100m], [new(0, 100, 3)]);
        var branch = Source([(100, 0), (100, 100)], [0m, 100m], [new(0, 100, 3)]);
        var gap = Source([(100.001, 0), (200.001, 0)], [0m, 100m], [new(0, 100, 3)]);

        Assert.Null(ProjectRouteBuilder.FindUniqueFullPath([stem, branch, main]));
        Assert.Null(ProjectRouteBuilder.FindUniqueFullPath([stem, gap]));
        Assert.NotNull(ProjectRouteBuilder.Build([(stem, false), (branch, false)], out _));
        Assert.Null(ProjectRouteBuilder.Build([(stem, false), (stem, true)], out var duplicateOrdinal));
        Assert.Equal(1, duplicateOrdinal);
        Assert.Null(ProjectRouteBuilder.Build([(stem, false), (main, true)], out var invertedOrdinal));
        Assert.Equal(1, invertedOrdinal);
    }

    [Fact]
    public void RejectsMissingWidthAndNonfiniteGeometry()
    {
        var shortProfile = Source([(0, 0), (100, 0)], [0m, 100m], [new(0, 99.999m, 3)]);
        var nonfinite = Source([(0, 0), (double.NaN, 0)], [0m, 100m], [new(0, 100, 3)]);

        Assert.Null(ProjectRouteBuilder.Build([(shortProfile, false)], out _));
        Assert.Null(ProjectRouteBuilder.Build([(nonfinite, false)], out _));
        Assert.False(ProjectRouteBuilder.TryMeasure(double.PositiveInfinity, out _));
    }

    private static ProjectRouteSource Source((double X, double Y)[] points, decimal[] offsets, ProjectRouteWidth[] widths) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), points.Select((point, index) =>
            new ProjectRouteSourceVertex(point.X, point.Y, new(offsets[index], 105 + point.X * 0.00001d, 11))).ToArray(),
            widths, Warranty);
}
