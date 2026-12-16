using System.Text.Json.Serialization;

namespace RoadGuardSystem.BusinessObjects.Inspections;

public interface ICrewIncidentDeviceInput
{
    Guid AssignmentId { get; }
    Guid DeviceId { get; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewIncidentReportInput(Guid AssignmentId, Guid DeviceId, int Round, Guid BatchId,
    Guid ClientResultId, string Reason, Guid[] BeforeCaptureOriginIds, CrewTaskBeforeLockProof? BeforeLock = null)
    : ICrewIncidentDeviceInput;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewIncidentVerificationRequest(string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewIncidentVerificationSubmission(Guid AssignmentId, Guid DeviceId, Guid VerificationAttemptId,
    CrewResultPhotoInput[] Photos) : ICrewIncidentDeviceInput;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewIncidentConclusion(string Decision, string Reason, string? Severity = null);
