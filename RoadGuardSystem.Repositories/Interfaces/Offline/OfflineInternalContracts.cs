using System.Text.Json;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Offline;

public sealed record OfflineDeviceRegisterData(Guid DeviceId, string EncryptionPublicKey, string SigningPublicKey);
public sealed record OfflineDeviceRevokeData(string Reason);
public sealed record OfflineSnapshotData(Guid DeviceRegistrationId, Guid TaskId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool PrepareFastTrackOffline = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool PrepareFieldPoints = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool PrepareFieldPolicyPoints = false);
public sealed record OfflineGrantItemData(Guid OriginId, string Kind, string CorePayloadHash, string EnvelopeHash,
    Guid TaskId, Guid AssignmentId, Guid SnapshotId, Guid? RepairResourceId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? PointResourceId = null);
public sealed record OfflineHandoverGrantData(Guid PackageId, Guid RecipientDeviceRegistrationId,
    OfflineGrantItemData[] Items, string Reason);
public sealed record OfflineGrantRevokeData(string Reason);
public sealed record OfflineOperationDescriptorData(Guid OriginId, Guid EffectId, string Kind, string EnvelopeHash,
    string CorePayloadHash, Guid TaskId, Guid AssignmentId, Guid SnapshotId, Guid? RepairResourceId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? PointResourceId = null);
public sealed record OfflineSourceManifestData(Guid SourceBatchId, Guid SourceDeviceRegistrationId,
    OfflineOperationDescriptorData[] Items, string Signature);
public sealed record OfflinePackageExportData(OfflineEncryptedPackage Package, string ExactCipherPackageJson,
    OfflineSourceManifestData Manifest, Guid? SourceFileId = null);
public sealed record OfflineRepairData(Guid ResourceId, string Action,
    RepairExecutionStartData? Start = null, RepairExecutionFinishData? Finish = null,
    RepairMeasurementAssessmentData? Assessment = null);
public sealed record OfflineOperationData(int SchemaVersion, Guid OriginId, Guid EffectId, string Kind,
    Guid OriginalActorId, Guid SourceDeviceId, Guid SnapshotId, Guid TaskId, Guid AssignmentId,
    string TaskVersion, string CorePayloadHash, Guid[] Dependencies, DateTimeOffset? ClaimedFinishedAt,
    FieldStartData? FieldStart = null, RepairFieldSubmissionData? FieldSubmission = null,
    OfflineRepairData? Repair = null, FieldActionData? FieldAction = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] OfflineTimeObservation? TimeObservation = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] OfflineFieldPointPayload? Point = null);
public sealed record OfflineSignedBatchData(Guid BatchId, Guid SourceDeviceRegistrationId,
    OfflineOperationData[] Operations, string Signature);
public sealed record OfflinePackageImportData(Guid BatchId, Guid PackageId, Guid GrantId,
    Guid RecipientDeviceRegistrationId, OfflineOperationData[] Operations, string SourceSignature,
    string RecipientSignature);
public sealed record OfflineCaptureArtifactData(OfflineCaptureManifest Manifest, string ManifestSignature,
    int ChunkIndex, OfflineEncryptedPackage Envelope);
public sealed record OfflineStartReconcileData(Guid BatchId, Guid OriginId);

public sealed record OfflineWorkflowFact(int Status, string? Code = null, object? Value = null,
    string? Version = null, bool Replayed = false);
public sealed record OfflineItemFact(Guid OriginId, string Kind, string State, string? Code,
    Guid? EffectId, Guid? CanonicalOriginId, bool DurableAcknowledgment, DateTimeOffset ServerReceivedAt,
    string TimeProvenance, string SyncLateness, DateTimeOffset? ClaimedFinishedAt,
    DateTimeOffset? VerifiedFinishedAt, DateTimeOffset? VerifiedSyncDueAt, object? Outcome,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] OfflineAdmissionReadbackFact? Admission = null);
public sealed record OfflineAdmissionReadbackFact(Guid Id, Guid ProjectId, Guid BatchId, Guid SourceBatchId,
    Guid SourceDeviceRegistrationId, Guid OriginId, Guid TaskId, Guid AssignmentId, Guid SnapshotId,
    Guid OriginalActorId, Guid CurrentImporterId, Guid? GrantId, string Status, OfflineCaptureReadbackFact[] Captures,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] OfflineTimeAssessment? TimeAssessment = null);
public sealed record OfflineCaptureReadbackFact(Guid CaptureOriginId, Guid? FileId, Guid? UploadId,
    string UploadStatus, string Purpose, string MediaType, string ChecksumSha256, long? DeclaredSizeBytes, long? SizeBytes, string? UploadFailureCode = null);
public sealed record OfflineBatchFact(Guid BatchId, OfflineItemFact[] Items,
    string LocalQueueInstruction = "KEEP_UNACKNOWLEDGED_OR_CONFLICTED_ITEMS",
    OfflineFastTrackIntakeFact? FastTrackOfflineIntake = null);
public sealed record OfflineFastTrackIntakeFact(Guid AuthorityId, DateTimeOffset AdmittedAt,
    DateTimeOffset SyncDueAt, DateTimeOffset EvidenceDueAt);
