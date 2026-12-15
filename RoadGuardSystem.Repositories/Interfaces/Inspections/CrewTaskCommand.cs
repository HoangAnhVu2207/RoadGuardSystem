using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Repositories.Inspections;

public enum CrewTaskAction
{
    List, Inbox, Get, Bundle, Evidence, Create, Assign, Reassign, Accept, Decline, Deadline,
    CaptureAdmission, ResultBatch, Progress, Complete, SubmitNormal, Results, Review,
    ListNormalPackages, GetNormalPackage, SubmitNormalPackage, DecideNormalPackage, DispatchNormalPackage,
    GetNormalExecution, ReviewNormalAttempt, ConfirmNormalPackage, WithdrawNormalPackage, LinkNormalRecurrence
}

public sealed record CrewTaskCommand(Guid ActorId, UserRoleCode Role, Guid? ProjectId, Guid? TaskId, CrewTaskAction Action,
    object? Input, string? Key = null, string? ExpectedVersion = null, CrewPreparation? Preparation = null);

public sealed record CrewBundleQuery(Guid AssignmentId, Guid? DeviceId);
public sealed record CrewPreparation(Guid AssignmentId, Guid DeviceId, Guid RegistrationId, string Version,
    int Round, string ManifestHash);

public sealed record CrewTaskResponse(int Status, string? Code = null, object? Value = null, string? Version = null,
    Guid? ResourceId = null, bool Replayed = false, Guid? HeldByTaskId = null, CrewPreparation? Preparation = null);
public sealed record CrewTaskEvidenceContent(string StorageUri, string MediaType, string ChecksumSha256, long SizeBytes, bool IsFrame);
