using System.Text;
using System.Security.Cryptography;
using FluentAssertions;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Defects;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Processing;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Implementations.Inspections;
using RoadGuardSystem.Services.Processing.Worker;
using Xunit;
using ArtifactProof = RoadGuardSystem.BusinessObjects.Processing.Worker.AiWorkerArtifact;

namespace RoadGuardSystem.UnitTests.Processing;

public sealed partial class RealAiCandidateFactsReaderTests
{
    [Fact]
    public async Task CrewTaskReferencesUseVerifiedTelemetryBytesAndRecheckAuthorityWithoutGrantingAiEndpoints()
    {
        var f = Facts();
        var bytes = Encoding.UTF8.GetBytes("1\n00:00:00,000 --> 00:00:03,000\nGPS(106.5, 10.5, 0)\n");
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var artifactId = Guid.NewGuid(); var fileId = Guid.NewGuid();
        var proof = ArtifactProof.Create(Guid.NewGuid(), f.Work.Id, f.Work.CurrentAttemptId, artifactId.ToString("D"), hash, bytes.Length, "TELEMETRY_SRT", null, null);
        proof.MarkRegistered(fileId);
        var file = StoredFile.Create(fileId, $"anh02/real/{f.Work.CurrentAttemptId:D}/{artifactId:D}", "srt", "application/x-subrip", bytes.Length, hash, null, DateTimeOffset.UtcNow, null);
        f = f with { Artifacts = [.. f.Artifacts, new(proof, file)] };
        var facts = (await Reader(f).ResolveAsync(Guid.NewGuid(), UserRoleCode.ProjectManager, f.Work.ProjectId, f.Detection.Id)).Facts!;
        var actor = Guid.NewGuid(); var taskId = Guid.NewGuid(); var defectId = Guid.NewGuid();
        var task = new FieldTaskViewFact(taskId, f.Work.ProjectId, defectId, null, "AI", facts.RouteVersionId,
            null, null, null, "PRE_MEASUREMENT", "MEASURE_ONLY", "NewAssigned", Guid.NewGuid(), actor, "AAAAAAAAB9E=", null, null, null, null);
        var source = new DefectSourcePage(defectId, new("UNKNOWN", null, null, null, null, null, null, null),
            [new("AI_DETECTION", f.Detection.Id, DetectionId: f.Detection.Id, JobId: f.Job.Id, Mode: "REAL")], [], null);
        var revoked = false; var sourceReads = 0; var corrupt = false; var changeLinks = false;
        var field = Mock<IFieldInspectionWorkflowRepository>((method, args) =>
        {
            method.Name.Should().Be(nameof(IFieldInspectionWorkflowRepository.ExecuteAsync));
            var command = (FieldWorkflowCommand)args![0]!;
            command.Admission.CallerRole.Should().Be(UserRoleCode.RepairCrew);
            if (command.Action == "location-sources")
            {
                sourceReads++;
                if (revoked && sourceReads > 1) return Task.FromResult(new FieldWorkflowResultFact(403, "access_forbidden"));
                return Task.FromResult(new FieldWorkflowResultFact(200, Value: changeLinks && sourceReads > 1 ? source with { Items = [] } : source));
            }
            return Task.FromResult(new FieldWorkflowResultFact(200, Value: task, Version: task.Version));
        });
        var scope = Mock<IProjectScopeGuard>((_, _) => Task.FromResult<ProjectAccessScope?>(new(task.ProjectId, UserRoleCode.RepairCrew, null)));
        var forbiddenTelemetryEndpoints = Mock<IAiVideoTelemetryRepository>((_, _) => throw new InvalidOperationException("Crew must not call PM/Operator telemetry endpoints"));
        var store = Mock<IAnh02ArtifactStore>((method, _) =>
        {
            method.Name.Should().Be(nameof(IAnh02ArtifactStore.OpenReadAsync));
            return Task.FromResult(new Anh02ArtifactRead(new MemoryStream(corrupt ? [0] : bytes), new(file.StorageUri, bytes.Length, hash, file.MimeType)));
        });
        var service = new FieldInspectionWorkflowService(field, scope, new Repo(f, f.Work.ProjectId), new AiVideoTelemetryService(forbiddenTelemetryEndpoints, store));
        async Task<FieldWorkflowResult> Read()
        {
            sourceReads = 0;
            return await service.ExecuteAsync(actor, UserRoleCode.RepairCrew, task.ProjectId, taskId, "get", null, null, null, default);
        }
        var positive = await Read();
        positive.Status.Should().Be(200);
        var view = positive.Value.Should().BeOfType<FieldTaskView>().Subject;
        view.DefectTarget.Should().BeNull();
        var reference = view.LocationReferences!.Items.Should().ContainSingle().Subject;
        reference.Source.Should().Be("DRONE_REFERENCE_EMBEDDED_SRT");
        reference.PositionMeaning.Should().Be("DRONE_REFERENCE_NOT_GROUND_LOCATION");
        reference.Longitude.Should().Be(106.5); reference.Latitude.Should().Be(10.5);
        reference.AccuracyMeters.Should().BeNull(); reference.TimestampMs.Should().Be(1500);
        reference.SourceVersion.Should().Be(facts.SourceVersion);
        revoked = true;
        (await Read()).Status.Should().Be(403);
        revoked = false; changeLinks = true;
        (await Read()).Status.Should().Be(409);
        changeLinks = false; corrupt = true;
        var failedSource = (await Read()).Value.Should().BeOfType<FieldTaskView>().Subject;
        failedSource.LocationReferences!.Items.Should().BeEmpty();
        failedSource.LocationReferences.UnavailableReason.Should().Be("location_source_unavailable");
        failedSource.DefectTarget.Should().BeNull();
        corrupt = false;
        task = task with { RouteVersionId = Guid.NewGuid() };
        var wrongRoute = (await Read()).Value.Should().BeOfType<FieldTaskView>().Subject;
        wrongRoute.LocationReferences!.Items.Should().BeEmpty();
        wrongRoute.LocationReferences.UnavailableReason.Should().Be("source_not_ready");
    }
}
