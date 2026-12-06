using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using Xunit;

namespace RoadGuardSystem.UnitTests.Repairs;

public sealed class H4RepairTaskFactoryTests
{
    private static readonly DateTimeOffset At = new(2026, 10, 6, 7, 0, 0, TimeSpan.Zero);
    [Theory]
    [InlineData(RepairMode.Normal, "NORMAL")]
    [InlineData(RepairMode.FastTrack, "CONDITIONAL_FT")]
    public void AssignedPlannedItemCreatesNativeReporterTaskWithImmutableRepairPin(RepairMode mode, string expected)
    {
        var item = Item(mode, true); var task = Create(item, item.AssignedBy!.Value);
        Assert.Equal(item.Id, task.RepairItemId); Assert.Equal(item.ProjectId, task.ProjectId);
        Assert.Equal(item.DefectId, task.DefectId); Assert.Null(task.SurveyId);
        Assert.Equal("REPORTER", task.SourceKind); Assert.Equal(expected, task.TaskMode);
        Assert.Equal(FieldInspectionPurpose.PostRepair, task.Purpose); Assert.Equal(2, task.LifecycleVersion);
    }
    [Fact]
    public void FieldObservationTaskRequiresExplicitObservationWithoutSurvey()
    {
        var item = Item(RepairMode.FastTrack, true);
        var observation = Guid.NewGuid();
        FieldInspectionTask CreateDiscovery(Guid? source, Guid? survey = null) => FieldInspectionTask.CreateRepair(
            Guid.NewGuid(), "discovery", item, survey, FieldDiscovery.SourceKind, Guid.NewGuid(), null, null, null,
            FieldInspectionPurpose.PostRepair, 1, "{}", null, At.AddDays(1), item.AssignedBy!.Value, fieldDiscoveryId: source);

        var task = CreateDiscovery(observation);
        Assert.Equal(observation, task.FieldDiscoveryId);
        Assert.Equal(FieldDiscovery.SourceKind, task.SourceKind);
        Assert.Equal(item.Id, task.RepairItemId);
        Assert.Null(task.SurveyId);
        Assert.Throws<ArgumentException>(() => CreateDiscovery(null));
        Assert.Throws<ArgumentException>(() => CreateDiscovery(Guid.Empty));
        Assert.Throws<ArgumentException>(() => CreateDiscovery(observation, Guid.NewGuid()));
    }
    [Fact]
    public void GenericOperationalTaskNeverAcquiresRepairRightOrItemPin()
    {
        var task = FieldInspectionTask.CreateOperational(Guid.NewGuid(), "measure", Guid.NewGuid(), Guid.NewGuid(),
            null, "REPORTER", Guid.NewGuid(), null, null, null, FieldInspectionPurpose.PostRepair, 1, "{}", null,
            At.AddDays(1), Guid.NewGuid());
        Assert.Equal("MEASURE_ONLY", task.TaskMode); Assert.Null(task.RepairItemId);
    }
    [Fact]
    public void UngivenItemCannotCreateAssignedRepairTask()
    {
        var item = Item(RepairMode.Normal, false);
        Assert.Throws<InvalidOperationException>(() => Create(item, item.ProposedBy));
    }
    [Fact]
    public void CallerCannotRelabelAnExistingAssignmentAsItsOwn()
    {
        var item = Item(RepairMode.Normal, true);
        Assert.Throws<InvalidOperationException>(() => Create(item, Guid.NewGuid()));
    }
    [Fact]
    public void HistoricalUnplannedFoundationItemCannotProduceExecutionTask()
    {
        var obligation = Obligation(); var actor = Guid.NewGuid();
        var item = RepairItem.Propose(Guid.NewGuid(), obligation, RepairMode.FastTrack, actor, UserRoleCode.ProjectManager, At);
        item.Assign(Guid.NewGuid(), actor, UserRoleCode.ProjectManager, At.AddMinutes(1));
        Assert.Throws<InvalidOperationException>(() => Create(item, actor));
    }

    [Theory]
    [InlineData(FieldInspectionPurpose.Verification, true)]
    [InlineData(FieldInspectionPurpose.PreMeasurement, true)]
    [InlineData(FieldInspectionPurpose.PostRepair, false)]
    public void ImageFreeVisitIsLimitedToSupportedMeasureOnlyPurposes(FieldInspectionPurpose purpose, bool allowed)
    {
        var task = FieldInspectionTask.CreateOperational(Guid.NewGuid(), "visit", Guid.NewGuid(), Guid.NewGuid(),
            null, "REPORTER", Guid.NewGuid(), null, null, null, purpose, 1, "{}", null, At.AddDays(1), Guid.NewGuid());
        bool Validate() => FieldVisitObservationValidation.Validate(task, "MEASUREMENT", 0, null, null,
            new("SITE_INACCESSIBLE", At, "Access closed"));
        if (allowed) Assert.True(Validate());
        else Assert.Throws<ArgumentException>(() => Validate());
    }

    [Theory]
    [InlineData(RepairMode.Normal)]
    [InlineData(RepairMode.FastTrack)]
    public void RepairModeCannotAcquireImageFreeVisitExceptionEvenWithVerificationPurpose(RepairMode mode)
    {
        var item = Item(mode, true);
        var task = FieldInspectionTask.CreateRepair(Guid.NewGuid(), "repair-visit", item, null, "REPORTER", Guid.NewGuid(),
            null, null, null, FieldInspectionPurpose.Verification, 1, "{}", null, At.AddDays(1), item.AssignedBy!.Value);
        Assert.Throws<ArgumentException>(() => FieldVisitObservationValidation.Validate(task, "MEASUREMENT", 0, null, null,
            new("SITE_INACCESSIBLE", At, "Access closed")));
    }
    [Fact]
    public void DiscoveredDefectKeepsConfirmedProjectAndRouteWithoutInferringGps()
    {
        var id = Guid.NewGuid();
        var project = Guid.NewGuid();
        var route = Guid.NewGuid();
        var defect = RoadGuardSystem.BusinessObjects.Defects.Defect.CreateFromFieldObservation(id, project, route,
            "PATCH", DefectSeverity.Low, null, At);

        Assert.Equal(id, defect.Id);
        Assert.Equal(project, defect.ProjectId);
        Assert.Equal(route, defect.RoadSectionVersionId);
        Assert.Equal(DefectStatus.Open, defect.Status);
        Assert.Null(defect.Geometry);
        Assert.Null(defect.SourceAIDetectionId);
        Assert.Equal(At, defect.ReportedAt);
    }

    private static FieldInspectionTask Create(RepairItem item, Guid actor) => FieldInspectionTask.CreateRepair(
        Guid.NewGuid(), "repair", item, null, "REPORTER", Guid.NewGuid(), null, null, null,
        FieldInspectionPurpose.PostRepair, 1, "{}", null, At.AddDays(1), actor);
    private static RepairItem Item(RepairMode mode, bool assigned)
    {
        var actor = Guid.NewGuid(); var item = RepairItem.ProposeWithPlan(Guid.NewGuid(), Obligation(), mode, actor,
            UserRoleCode.ProjectManager, At, new("explicit repair plan", "checklist-v1"));
        if (assigned)
        {
            if (mode == RepairMode.Normal) item.Approve(Guid.NewGuid(), UserRoleCode.Supervisor, At.AddMinutes(1));
            item.Assign(Guid.NewGuid(), actor, UserRoleCode.ProjectManager, At.AddMinutes(2));
        }
        return item;
    }
    private static RepairObligation Obligation() => RepairObligation.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        RepairObligationKind.FormalRepair, true, RepairActualScope.Create(Guid.NewGuid(), Guid.NewGuid(), "TEST_FRAME", "road", 0, 10, 0, 1));
}
