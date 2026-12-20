using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;
using Xunit;

namespace RoadGuardSystem.UnitTests.Repairs;

public sealed class FieldRepairPointTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TwoPointsUnderOneTaskKeepIndependentAssessmentsExecutionAndSourceVerification()
    {
        var project = Guid.NewGuid(); var task = Guid.NewGuid(); var assignment = Guid.NewGuid(); var crew = Guid.NewGuid();
        var left = FieldRepairPoint.Record(Guid.NewGuid(), project, task, assignment, crew, Now);
        var right = FieldRepairPoint.Record(Guid.NewGuid(), project, task, assignment, crew, Now);
        var assessment = Guid.NewGuid(); var origin = Guid.NewGuid();
        left.Assess(assessment, crew);
        left.Start(origin, assessment, crew, FieldPointWindow.Inherit(Guid.NewGuid(), Now, Now.AddHours(24), Now, Now.AddHours(48)), Now);
        Assert.Equal(task, left.ParentTaskId); Assert.Equal(task, right.ParentTaskId);
        Assert.Equal(assignment, left.ParentAssignmentId); Assert.Equal(assignment, right.ParentAssignmentId);
        Assert.Equal("IN_PROGRESS", left.State); Assert.Equal("RECORDED", right.State);
        Assert.Null(right.StartOriginId); Assert.Null(right.LatestAssessmentId);
        Assert.Null(left.ConfirmedDefectId); Assert.Null(right.ConfirmedDefectId);
        Assert.Throws<InvalidOperationException>(() => left.Assess(Guid.NewGuid(), crew));
        Assert.Throws<InvalidOperationException>(() => left.Finish(Guid.NewGuid(), Guid.NewGuid(), crew, Now.AddMinutes(1)));
        Assert.Null(left.FinishedAt);
    }

    [Fact]
    public void NeitherWrongCrewNorExpiredWindowCanCreateStartOrReplacePinnedAssessment()
    {
        var crew = Guid.NewGuid(); var point = Point(crew); var assessment = Guid.NewGuid();
        point.Assess(assessment, crew);
        var window = FieldPointWindow.Inherit(Guid.NewGuid(), Now, Now.AddHours(24), Now, Now.AddHours(48));
        Assert.Throws<InvalidOperationException>(() => point.Start(Guid.NewGuid(), assessment, Guid.NewGuid(), window, Now));
        Assert.Throws<InvalidOperationException>(() => point.Start(Guid.NewGuid(), assessment, crew, window, Now.AddHours(24)));
        Assert.Throws<InvalidOperationException>(() => point.Start(Guid.NewGuid(), Guid.NewGuid(), crew, window, Now));
        Assert.Equal("ASSESSED", point.State); Assert.Null(point.StartedAt); Assert.Null(point.StartOriginId);
    }

    [Fact]
    public void CompletedWorkAndSubmitDoNotMeanAcceptedAndSupervisorCannotConfirmFastTrack()
    {
        var crew = Guid.NewGuid(); var point = Point(crew); var assessment = Guid.NewGuid(); var start = Guid.NewGuid();
        point.Assess(assessment, crew);
        point.Start(start, assessment, crew, FieldPointWindow.Inherit(Guid.NewGuid(), Now, Now.AddHours(24), Now, Now.AddHours(48)), Now);
        point.Finish(Guid.NewGuid(), start, crew, Now.AddMinutes(1));
        var submission = Guid.NewGuid(); point.Submit(submission, crew);
        Assert.Equal("PENDING_REVIEW", point.State); Assert.Null(point.ConfirmedAt); Assert.Null(point.ConfirmedDefectId);
        Assert.Throws<InvalidOperationException>(() => point.Confirm(Guid.NewGuid(), UserRoleCode.Supervisor, submission, Guid.NewGuid(), Now.AddMinutes(2)));
        Assert.Equal("PENDING_REVIEW", point.State);
        var pm = Guid.NewGuid(); var defect = Guid.NewGuid();
        point.Confirm(pm, UserRoleCode.ProjectManager, submission, defect, Now.AddMinutes(2));
        Assert.Equal("CONFIRMED", point.State); Assert.Equal(pm, point.ConfirmedBy); Assert.Equal(defect, point.ConfirmedDefectId);
        Assert.Throws<InvalidOperationException>(() => point.Confirm(pm, UserRoleCode.ProjectManager, submission, defect, Now.AddMinutes(3)));
    }

    [Fact]
    public void SupplementKeepsOriginalWindowAndRequiresCurrentSubmissionBeforeFinal()
    {
        var crew = Guid.NewGuid(); var pm = Guid.NewGuid(); var point = Point(crew);
        var assessment = Guid.NewGuid(); var start = Guid.NewGuid(); var parentOrigin = Guid.NewGuid();
        point.Assess(assessment, crew);
        point.Start(start, assessment, crew, FieldPointWindow.Inherit(parentOrigin, Now, Now.AddHours(24), Now, Now.AddHours(48)), Now);
        point.Finish(Guid.NewGuid(), start, crew, Now.AddMinutes(1));
        var first = Guid.NewGuid(); point.Submit(first, crew);
        point.RequestSupplement(pm, UserRoleCode.ProjectManager, first);
        var next = Guid.NewGuid(); point.Submit(next, crew);
        Assert.Equal(parentOrigin, point.ParentStartOriginId);
        Assert.Equal(Now.AddHours(24), point.OriginalWindowExpiresAt);
        Assert.Equal(Now, point.StartedAt);
        Assert.Throws<InvalidOperationException>(() => point.Confirm(pm, UserRoleCode.ProjectManager, first, Guid.NewGuid(), Now.AddHours(2)));
        Assert.Equal(next, point.LatestSubmissionId); Assert.Equal("PENDING_REVIEW", point.State);
    }

    [Fact]
    public void IncidentAndNonSuccessDispositionPreserveThePerformedFactsAndCannotRenewExecution()
    {
        var crew = Guid.NewGuid(); var pm = Guid.NewGuid(); var point = Point(crew);
        var assessment = Guid.NewGuid(); var start = Guid.NewGuid();
        point.Assess(assessment, crew);
        point.Start(start, assessment, crew, FieldPointWindow.Inherit(Guid.NewGuid(), Now, Now.AddHours(24), Now, Now.AddHours(24)), Now);
        Assert.Throws<InvalidOperationException>(() => point.ReportIncident(Guid.NewGuid()));
        point.ReportIncident(crew);
        Assert.Equal("INCIDENT_REVIEW", point.State); Assert.Null(point.FinishedAt);
        Assert.Throws<InvalidOperationException>(() => point.ResolveIncident(pm, UserRoleCode.Supervisor, "NORMAL_REQUIRED"));
        point.ResolveIncident(pm, UserRoleCode.ProjectManager, "NORMAL_REQUIRED");
        Assert.Equal("NORMAL_REQUIRED", point.State); Assert.Null(point.ConfirmedAt);
        Assert.Equal(start, point.StartOriginId); Assert.Equal(Now.AddHours(24), point.OriginalWindowExpiresAt);
        Assert.Throws<InvalidOperationException>(() => point.Finish(Guid.NewGuid(), start, crew, Now.AddMinutes(1)));
        Assert.Throws<InvalidOperationException>(() => point.Assess(Guid.NewGuid(), crew));
        Assert.Throws<InvalidOperationException>(() => point.ResolveIncident(pm, UserRoleCode.ProjectManager, "SOURCE_REJECTED"));
    }

    [Fact]
    public void RejectingCurrentResultRetainsItsFinishSubmissionAndNeverConfirmsIt()
    {
        var crew = Guid.NewGuid(); var pm = Guid.NewGuid(); var point = Point(crew);
        var assessment = Guid.NewGuid(); var start = Guid.NewGuid(); var finish = Guid.NewGuid(); var submission = Guid.NewGuid();
        point.Assess(assessment, crew);
        point.Start(start, assessment, crew, FieldPointWindow.Inherit(Guid.NewGuid(), Now, Now.AddHours(24), Now, Now.AddHours(24)), Now);
        point.Finish(finish, start, crew, Now.AddMinutes(1)); point.Submit(submission, crew);
        Assert.Throws<InvalidOperationException>(() => point.RejectResult(pm, UserRoleCode.ProjectManager, Guid.NewGuid()));
        point.RejectResult(pm, UserRoleCode.ProjectManager, submission);
        Assert.Equal("INCIDENT_REVIEW", point.State); Assert.Equal(finish, point.FinishOriginId);
        Assert.Equal(submission, point.LatestSubmissionId); Assert.Null(point.ConfirmedAt);
        point.ResolveIncident(pm, UserRoleCode.ProjectManager, "SOURCE_REJECTED");
        Assert.Equal("SOURCE_REJECTED", point.State); Assert.Null(point.ConfirmedDefectId);
    }

    [Fact]
    public void ProjectManagerStopIsSeparateFromCrewExecutionAndPreservesTheOriginalWindow()
    {
        var crew = Guid.NewGuid(); var pm = Guid.NewGuid(); var point = Point(crew);
        Assert.Throws<InvalidOperationException>(() => point.StopByProjectManager(pm, UserRoleCode.ProjectManager));
        var assessment = Guid.NewGuid(); var start = Guid.NewGuid();
        point.Assess(assessment, crew);
        point.Start(start, assessment, crew, FieldPointWindow.Inherit(Guid.NewGuid(), Now, Now.AddHours(24), Now, Now.AddHours(24)), Now);
        Assert.Throws<InvalidOperationException>(() => point.StopByProjectManager(crew, UserRoleCode.RepairCrew));
        point.StopByProjectManager(pm, UserRoleCode.ProjectManager);
        Assert.Equal("INCIDENT_REVIEW", point.State); Assert.Equal(crew, point.CrewId);
        Assert.Equal(start, point.StartOriginId); Assert.Null(point.FinishOriginId); Assert.Null(point.ConfirmedAt);
        point.ResolveIncident(pm, UserRoleCode.ProjectManager, "NORMAL_REQUIRED");
        Assert.Equal(Now.AddHours(24), point.OriginalWindowExpiresAt);
        Assert.Throws<InvalidOperationException>(() => point.StopByProjectManager(pm, UserRoleCode.ProjectManager));
    }

    private static FieldRepairPoint Point(Guid crew)
        => FieldRepairPoint.Record(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), crew, Now);
}
