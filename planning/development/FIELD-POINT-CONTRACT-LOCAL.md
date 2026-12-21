# Field points — integrated local backend contract

Status: **CURRENT_VERIFIED — focused local backend checks**, not published or deployed. Base: `355e70daf2a347d752fe239c65403ea6c8379d02`. Owner approved the unified flow and delegated remaining design decisions. This describes the integrated source/point/NORMAL/signed backend contract. Final verification results and exact limitations are in the implementation record; no app, CI or deployment acceptance is implied.

## Source and result are independent

One existing task/assignment owns multiple new point identities. A point shares its ID with its FieldDiscovery source, but has a separate rowversion and lifecycle. Creating/submitting a source creates no additional Crew task/assignment, Defect, repair item or execution authorization. Existing V1 observations/child tasks retain their old contracts.

`POST /api/v1/projects/{projectId}/field-inspection-tasks/{taskId}/repair-points`

- Current assigned Crew, active project/membership and parent in progress/supplement required.
- Body: `{ "clientObservationId": "<stable UUID>", "assignmentId": "<current UUID>" }`; unknown properties rejected.
- `Idempotency-Key` and strong parent-task `If-Match` required. Fetch the parent task to obtain the actual ETag; do not strip `W/`.
- 201: point view, strong point ETag, Location, private/no-store. Same origin/content reuses the point; key/body mismatch returns409. A legacy observation cannot be adopted into this new identity scheme silently.

`GET /api/v1/projects/{projectId}/field-repair-points/{pointId}`

- Crew owns the point; PM/SUP require current project scope and cannot read draft sources.
- Returns point state and `version` independently of `sourceState`, `defectId` and `sourceVersion`.
- Point state `RECORDED` and source state `PENDING_PM` are valid together. Neither means a repair is ready or accepted.

`GET /api/v1/projects/{projectId}/field-repair-points`

- Optional `parentTaskId`, `state`, `limit`1–100 (default50), protected `cursor`.
- Stable ID order; cursor binds actor/role/project/parent/state/limit. Do not reuse it with different filters or a different session actor. Current authority is reapplied; no frozen snapshot promise.
- Returns `{ items, nextCursor, limit }`. An empty page is valid.

`POST /api/v1/projects/{projectId}/field-repair-points/{pointId}/source-submissions`

- Current original assigned Crew; required key and strong quoted **sourceVersion**, not the point ETag.
- Reuses `FieldDiscoverySubmitInput`, including stable `originId`, description, active defect type, severity, observedAt and optional scope/measurements/location/checklist/grant/evidence.
- File references are resolved against actual private file/upload/project/target/uploader/checksum/VERIFIED facts. No request flag can mark bytes VERIFIED.
- Stores the immutable source submission and its reasons; source becomes `PENDING_PM`. No automatic creation of a Defect or child task even if legacy FastTrack eligibility would have passed.
- Source publication, audit, existing supported `field.observation.submitted.v1` outbox event and receipt commit together. Replay does not publish another event.
- Returns `FieldDiscoveryView` and strong **source** ETag. Existing source read/PM decision routes continue to apply, including the required actual BEFORE photo for KEEP_NEW.
- A point submitted through legacy `POST .../field-observations/{id}/submissions` is rejected409 `field_point_requires_point_workflow`. Legacy observations are unaffected.

Mutation failures use ProblemDetails with `code` and `correlationId`:400 validation/malformed strong version,401 credential failure,403 current actor/scope/assignment or CSRF denial,404 unavailable/hidden resource,409 stale version/duplicate content/state,428 missing preconditions. Cookie unsafe requests retain CSRF; no security or signature bypass.

## Window decision and current implementation limit

Every B/C point inherits A's accepted original start, capped at24 hours and the earlier pre-issued grant expiry. Creating a point, retrying, receiving/syncing it or changing a due date cannot renew this clock. The resolver reads actual durable parent first-start/authorization facts within the transaction. Claimed offline time without a verified original source remains unverified; it cannot inherit a fabricated execution window from receipt time. Source recording remains possible when execution is blocked.

The current source-submission reason list always includes `POINT_EXECUTION_ASSESSMENT_REQUIRED`. It can also contain MEASURE_ONLY, grant, original-time/window, policy, coverage and location reasons. **This source response is not execution admission.**

Online execution, private MinIO upload, independent source matching/correction, role-aware history/timeline, actual notification dispatch/inbox and opt-in signed V3 adapters are implemented locally. See the finite signed action list and explicit online PM commands below. Earlier online-only checkpoints remain historical in the implementation record, not current contract limitations.

No Web/Mobile application or production acceptance is claimed. Existing signed V1 canonical bytes and legacy execution remain their existing contract.

## Point execution, photos and review

Prefix for this table: `/api/v1/projects/{projectId}`. Every POST requires `Idempotency-Key`; cookie POST also requires the existing antiforgery cookie and `X-CSRF-TOKEN`. Bearer transport does not remove role/scope/version guards. Never send API credentials to storage PUT.

| Method and suffix | Actor | Required If-Match | Body / result |
|---|---|---|---|
| GET `/field-inspection-tasks/{taskId}/point-execution-grants` | Current PM / assigned Crew | None | Explicit point capabilities only; legacy grants are excluded. |
| POST same suffix | PM | Parent task ETag | `FieldDiscoveryGrantInput`; returns `{flowVersion:2,executionMode:"CONDITIONAL_FT",grant}`. Returned ETag is the grant version. |
| POST `/field-repair-points/{pointId}/assessments` | Original assigned Crew | Point ETag | `{originId,source,photos}`. `source` uses `FieldDiscoverySubmitInput`, same originId and empty nested evidence. Measurements/location/policy pins are durable before START. Reason codes are a preview, not permanent permission. |
| POST `…/{pointId}/starts` | Original assigned Crew | Point ETag | `{originId,dependencyId}`; dependencyId is the latest assessment entry ID. Rechecks current capability/authority/policy/coverage/scope/evidence/original window. |
| POST `…/{pointId}/finishes` | Original assigned Crew | Point ETag | `{originId,dependencyId}`; dependencyId is this point START origin ID. Recording a late finish does not establish acceptance. |
| POST `…/{pointId}/submissions` | Original assigned Crew | Point ETag | `{originId,assessmentId,startOriginId,finishOriginId,photos}`; before/measurement file and capture pins must equal the started assessment. |
| POST `…/{pointId}/reviews` | PM | Point ETag | `{originId,submissionId,decision,reason}`; `ACCEPT` or `REQUEST_SUPPLEMENT`. Source verification is independent. SUP is denied. |
| POST `…/{pointId}/final-confirmation` | PM | Point ETag | `{originId,reviewId,reason}`; requires accepted current review and rechecks retained source/evidence/time basis. Review alone is not final. |
| GET `…/{pointId}/history?afterEntryId=…` | PM / original Crew | None | Page of100 immutable entries with payload, photo pins, reasonCodes, original parent start/window and server-recorded time. SUP is denied this history reader. |

Each photo input is `{fileId,captureOriginId,purpose,checksumSha256,fileVersion,capturedAt?,captureFacts?}`. `purpose` is `BEFORE`, `MEASUREMENT` or `AFTER`. `fileVersion` comes from the actual VERIFIED upload, not a guessed GUID or client flag. Each set requires3–5 distinct files and distinct hashes; one image cannot count as multiple captures/sets.

Storage purposes are separate strings: `FIELD_OBSERVATION_BEFORE`, `FIELD_POINT_MEASUREMENT`, `FIELD_POINT_AFTER`. Use ordinary private upload create → exact signed part URL PUT → complete → verification. Set projectId and targetId to the actual project and point. BEFORE/MEASUREMENT upload is allowed before START; AFTER after FINISH or during permitted supplementation. Files remain private. Typed point evidence participates in retained file references. Legacy H4 evidence-purpose numeric values are unchanged.

Execution replies contain `{entryId,point,reasonCodes}`. Command replay returns the original committed outcome, not a rewritten history. Reusing an origin/key with different content conflicts. History-page ETag is a representation hash; use `history.point.version` or GET point ETag for commands, not the page ETag. Source commands still use the independent sourceVersion.

The parent task retains its original mode. An explicit PM-issued point capability authorizes its bounded B/C scope; existing MEASURE_ONLY tasks/grants are not silently upgraded. B/C use the accepted original parent first-start and earlier grant expiry. An unknown original time cannot become verified through sync/receipt time.

Accepted new point work owns its immutable point result and scope. It does not manufacture a native RepairItem/RepairDecision or close Case/Defect. Native formal package creation shares the physical-road reservation check: active point work conflicts, and the same accepted Defect/point scope cannot be repaired again as a fresh formal package. Existing unrelated/native obligations remain unchanged.

## NORMAL coordination

Prefix remains the project prefix above. Native NORMAL proposal, SUP approval, native task assignment, Crew execution, PM review and SUP final rules remain in force. Grouping is coordination metadata, not a new Defect or replacement state machine.

| Method and suffix | Actor / purpose |
|---|---|
| GET `/normal-dispatch-candidates` | PM/SUP; actual items, context, itemVersion and versioned suggestions/exclusions. |
| POST `/repair-packages/{packageId}/items/{itemId}/grouping-contexts` | SUP; required native item If-Match. Body `{expectedLatestContextId,sourceSubmissionId,sourceHash,roadPart,methodCode,isUrgent,reason}`. Source must be real accepted FIELD measurement, verified Defect and exact approved plan/frame. SUP explicitly attests road part/method compatibility; BE never guesses missing chainage/method. |
| GET `/normal-dispatch-groups?limit=20&afterGroupId=…` | Current PM/SUP/Crew. Limit1–50, stable ID order, marker must be in the currently readable project scope. This is a live view, not a frozen snapshot. Crew sees assigned member facts only. |
| POST `/normal-dispatch-groups` | PM; body `{name,members:[{itemId,contextId,itemVersion}]}`. All selected members reserve atomically; max100, at least2. Each source/context/version is rechecked. |
| GET `/normal-dispatch-groups/{groupId}` | Scoped read; strong group ETag covers current member versions. |
| POST `…/{groupId}/dispatches` | PM; group If-Match. Body `{crewId,members:[{itemId,itemVersion,assignment}]}`; assignment is the unchanged native `RepairItemAssignData`, NORMAL only and its task assignedToUserId must equal crewId. All native assignments/intent/steps/receipt commit in one transaction. One denial rolls everything back. 201 returns `{intentId,groupId,state:"COMMITTED"}`. |
| GET `…/{groupId}/dispatches/{intentId}` | PM/SUP; retained per-member committed steps. Missing/inconsistent steps are a409 conflict, not partial success presented as complete. |
| POST `…/{groupId}/closure` | PM; group If-Match, `{completed,reason}`. Completion requires every retained member's real valid native final result. Cancellation releases group reservations and retains all members/native tasks. |

Suggestions partition by project, physical road, route version, explicit location frame, declared road part and compatible method. They enforce total `max(chainage)−min(chainage)≤100m`, not chaining100m between adjacent pairs. Missing/ambiguous facts and urgent/conflicting work are excluded with reasons. Suggestions themselves grant no authority.

Read per-member states and confirmedCount independently. `recordedState` retains the original closure; `state=COMPLETION_INVALIDATED` signals that current results/responsibility no longer support that historical completion. A moved responsibility is shown as `RESPONSIBILITY_CHANGED` with new Crew/task/version redacted from the old project. Crew pages declare `ASSIGNED_MEMBERS_ONLY`; their count is only the visible subset.

## Current acceptance boundary

The implementation record tracks exact superseding original TRX runs and source versions, including actual signed capture/admission/handover checks. Backend checks do not establish Android, Web, CI or Ubuntu acceptance. This file is a local integration contract; deployment remains a separately authorized operation.


## Incident and rejected-result disposition — local implementation

These are non-success states, not completion counters or a substitute for NORMAL approval.

- POST `/field-repair-points/{pointId}/incidents`: original Crew, current strong point If-Match and Idempotency-Key; `{originId,startOriginId,reason,photos:[]}`. The original START must exist and match. State becomes `INCIDENT_REVIEW` from IN_PROGRESS, FINISHED, PENDING_REVIEW or SUPPLEMENT_REQUIRED. No FINISH is manufactured. Optional photos are 0–5 actual verified AFTER-purpose files, when such uploads are already allowed by the existing lifecycle; stopping in-progress work does not require a fake FINISH to submit an incident. Existing pinned BEFORE/MEASUREMENT facts remain. No new incidental upload purpose is advertised.
- POST existing `/reviews` also accepts `decision:"REJECT"` for the exact current submission. It retains FINISH, submission and evidence, appends RESULT_REJECTED and enters INCIDENT_REVIEW. REQUEST_SUPPLEMENT and ACCEPT retain their distinct meanings.
- POST `/field-repair-points/{pointId}/dispositions`: current PM, strong current point If-Match and Idempotency-Key; `{originId,incidentId,disposition,reason,sourceVersion}`. `incidentId` is the actual INCIDENT, RESULT_REJECTED or STOP_ORDER **entry ID**, not its origin ID; sourceVersion is the current raw source rowversion from GET point. `NORMAL_REQUIRED` requires the separate source to have KEEP_NEW/LINK_EXISTING and an actual same-project accepted Defect; `SOURCE_REJECTED` requires REJECT with no Defect link. Undecided/supplement-pending source, foreign incident or stale source/point version is denied.
- The disposition is terminal for this execution. START, original parent window, assessment, performed FINISH (if any), source decisions and receipts are retained. It does not confirm a result or close Case/Defect. The execution reservation is released; native parent handover/cancellation still enforces its own performed-work facts and authority.
- NORMAL_REQUIRED is an outstanding continuation, not a fabricated native item or a success result. PM creates the real package/obligation/proposal through existing APIs, then SUP approval and actual assignment are required. No Crew child task is created by the incident/disposition command itself.
- PM can open retained assessment/incident/submission files after source publication through the protected file reader. SUP can read only the effective confirmed result submission's files; unresolved/rejected incidents are not promoted to SUP confirmation.
- Immutable outbox events: `field.point.incident.v1` to current PM; `field.point.result_rejected.v1` and `field.point.disposition.v1` to assigned Crew. None is a confirmed-success notification to SUP. Dispatcher verifies each actual immutable entry before inbox delivery.
- Additive migration `20261219231605_FieldPointIncidentDispositions` expands only the point state/entry checks and adds a disposition history trigger. It does not edit historical 355 migrations. SQL rejects reopening a disposed execution (53323) and destructive downgrade with incident history (53324).

The finite V3 adapter below uses the existing snapshot/signature/admission/capture/handover engine. PM source review, stop, disposition and final decisions remain online; they are not additional Crew signed actions.


Crew incident, PM rejection and the explicit PM stop route below all preserve performed facts. Pending-work guards remain until an actual supported disposition; no administrative data clearing substitutes for one.


## PM stop recovery

PM can now POST `/field-repair-points/{pointId}/stop-orders` with `{originId,startOriginId,reason}`, current strong point If-Match and Idempotency-Key. A Crew or SUP caller is denied. This records STOP_ORDER under the actual PM, enters INCIDENT_REVIEW, preserves the original Crew/START/window and any real FINISH, and notifies Crew. Its entry ID is a valid incidentId for the existing disposition command. This never accepts the result.

New START requires a published source in PENDING_PM/KEEP_NEW/LINK_EXISTING, with the other existing authority/evidence/window guards. After a PM stop, if the source was awaiting an unavailable Crew supplement, PM can reject that source through the existing versioned source decision endpoint. This recovery permission is limited to the stopped point and REJECT; it cannot invent a source or approve missing proof. Source-dependent dispositions and native NORMAL approval remain separate.


## Additive signed point transport — V3 (locally backend-verified)

This extends the existing offline engine and storage admission; it does not replace the V1/V2 queue or change their canonical bytes. No Android or deployment acceptance is implied.

- Prepare an actual Crew/device/task snapshot with `prepareFieldPoints: true`. Keep `prepareFastTrackOffline` false; these are distinct authorities. The snapshot includes `fieldPointAuthority` version3 with actual pre-issued grants, original parent window and current point versions. No grant is invented during sync.
- An operation uses schemaVersion3 and exactly one `point` body. The descriptor/grant pin is `pointResourceId`; `repairResourceId` remains null. Never substitute a point for a native RepairItem FK.
- Finite point action/kind pairs: record/POINT_RECORD, source/POINT_SOURCE, assess/POINT_ASSESSMENT, start/POINT_START, finish/POINT_FINISH, submit/POINT_SUBMISSION, incident/POINT_INCIDENT. PM source/review/stop/final commands stay online.
- The point body contains pointId, action, typed body and signed captures. Record uses pointId=clientObservationId=originId=effectId. Subsequent origin/effect IDs identify actual immutable source/point entries. Command body identities must match the envelope.
- Sign through the existing canonical manifest/envelope protocol. Keep actor, source device, task, assignment, snapshot, origin/effect, exact point payload/hash and dependency IDs unchanged on retry. Never regenerate them after response loss. Private device keys remain on the app.
- Source, assessment, result and incident bodies send empty evidence/photo arrays. Declare captures with original captureOriginId, BEFORE/MEASUREMENT/AFTER purpose, SHA256, actual MIME/length, optional capture time/facts. The server resolves VERIFIED private file IDs; client-supplied VERIFIED flags/file substitutions are not accepted. Record/START/FINISH cannot carry captures.
- Stage the actual signed batch first. Use its actual admission ID and declared capture ID with the existing `/api/v1/offline/uploads` workflow. The upload target remains the parent task, purpose is the native BEFORE/MEASUREMENT/AFTER value, and immutable signed binding proves the point/assignment/original Crew/device. PUT bytes to the unchanged signed URL, complete and wait for actual verification, then retry the original batch.
- A capture reused in a later command must preserve its exact declaration, point, original task/assignment/actor/device. Result submission reuses the immutable assessment BEFORE/MEASUREMENT selection and declares new AFTER evidence. Three to five distinct verified images per required group still apply.
- Use explicit operation dependencies for new records and mutations in a prepared batch. A new snapshot may pin an existing point version for continuation; it never resets the parent start/window. A stale version conflicts. A durable flag alone cannot establish replay: server also joins the real typed effect and immutable context/hash.
- START/FINISH have a single explicit UTC claimed `point.occurredAt`. Do not send competing outer claimedFinishedAt/timeObservation/native bodies. `startedAt`/`finishedAt` are server admission timestamps for V3, while `claimedStartedAt`/`claimedFinishedAt` preserve device claims. `executionTimeBasis=OFFLINE_UNCERTAIN` is not physical time verification. Mixed sources fail closed pending supported reconciliation.
- START must be admitted inside the inherited original parent/grant window. FINISH received later can reach explicit PM result review only when the signed declarations remain ordered/in-window and the original START was actually admitted in-window. Late FINISH requires FT_RECONCILED_EVIDENCE_REVIEW_V2 with timingExceptionAcknowledged=true and all existing confirmations. No first late START receives retrospective permission.
- Anonymous/wrong scope cannot read private bytes. Current PM may inspect submitted point evidence through the protected file reader; SUP sees effective submitted evidence only after confirmation. Technical importer ownership remains distinct from original Crew identity.

Local verification evidence and remaining unsupported/unchecked cases are recorded in FIELD-DEFECT-DISPATCH-FASTTRACK-IMPLEMENTATION.md. No external app or deployment acceptance is implied; see the final local checkpoint for exact supported scope and limits.

## Crew source matching and explicit source corrections

Locally backend-verified implementation; this does not imply deployed or app support.

`GET /api/v1/projects/{projectId}/candidates?sourceKind=FIELD_OBSERVATION&sourceId={pointId}&expand=true`
uses the existing candidate family. Current PM/project authority is required on every read. It returns the actual source version, geometry/context version, bounded items, target versions, reasons and source evidence file references. A draft is hidden. Matching does not link anything, create a repair or grant permission. No numeric confidence score is added. `priorityGroup` is the existing segment grouping, not a business score.

For Crew sources, coordinates/checklist remain declared observations. The response does not fabricate a measured distance from unconfirmed coordinates: distance is null with `NOT_MEASURED`, `FIELD_POSITION_UNCONFIRMED` or the explicit declared-segment status. Incomplete historical geometry metadata permits manual review with `GEOMETRY_METADATA_UNAVAILABLE_MANUAL_REVIEW`; it never authorizes geometric writes. Candidates are restricted to the same project, route and defect type. Repaired targets carry `TARGET_REPAIRED_REVIEW_RECURRENCE`; this is a review warning, not a recurrence decision or reopened obligation. `expand=false` keeps the established segment/neighbor filter. Re-query after source, geometry or candidate changes; stale cursors conflict.

`POST /api/v1/projects/{projectId}/field-observations/{observationId}/decisions` retains the four source decisions. Use the strong source ETag and stable key. For a new point, LINK_EXISTING also requires `defectVersion`, the exact raw target version from a current read/candidate. Missing target version returns428 `target_version_required`; stale target returns409 `concurrency_conflict`. Legacy observation requests retain their original optional shape. KEEP_NEW/source acceptance does not accept the point result or close a Case/Defect.

`POST /api/v1/projects/{projectId}/field-repair-points/{pointId}/source-corrections` is PM-only. Use a strong **point** If-Match and stable key. Body:

```json
{
  "originId": "<stable command UUID>",
  "supersedesDecisionId": "<actual current DECISION/CORRECTION entry UUID>",
  "action": "UNLINK",
  "reason": "Explicit source correction rationale",
  "sourceVersion": "<raw current source version>"
}
```

These descriptive placeholders are not runnable requests. Read IDs/versions from actual resources.

- `UNLINK` clears only the current source association and returns the source to PENDING_PM. It retains old Defects, original decision/evidence and performed point history. A later source decision is separate.
- `RELINK` additionally needs a different `defectId` and its exact raw `defectVersion`. The actual same-project target and both source/point versions are locked and checked.
- `REJECT` clears the association and records source REJECT with a reason. It does not undo construction or delete the old Defect.
- Only previously accepted **new-point** sources qualify. Legacy attached repairs remain on their existing correction flow. The superseded entry must have the exact current source version; an old history entry is not a current decision.
- Once START exists, first use an actual incident/PM stop flow. The point remains INCIDENT_REVIEW after source correction; UNLINK/RELINK does not resume work or reset its original window. Resolve the held work through the existing explicit non-success disposition and, when needed, a new authorized NORMAL workflow.
- CONFIRMED source/result mappings stay immutable (`point_confirmed_source_immutable`). A source edit is not a way to move a historical accepted repair to another Defect or reopen a resolved obligation. Recurrence/new work requires its separate supported workflow.
- The response is a source view. Its ETag versions the **source**, not the point; refresh point detail before another point command.
- Concurrent stale corrections conflict; exact key/body retries return the retained outcome. Correction history includes previous state/target and the superseded decision. No old receipt is rewritten.

Source decisions and corrections enqueue `field.observation.reviewed.v1` atomically. Its actual immutable entry and original Crew recipient are checked by the dispatcher. A notification retry does not rerun the business decision. No email channel is implied.


## New damage after an immutable point confirmation

`previousPointConfirmationId` is an optional additive field on a **new-point KEEP_NEW source decision**. Omitted/null preserves older JSON. It names the actual prior `CONFIRMED` point-entry ID, not a native RepairDecision. PM supplies an explicit reason and the strong current source version. Backend checks the same project, actual confirmed point/source/durable receipt, different new source, matching defect type and overlapping exact physical/route/set/layout/slab frame. Both new source creation (server timestamp) and declared observation must follow the earlier confirmation. A device claim is still not verified physical occurrence time. An unavailable reference or mismatched source conflicts; other decision actions reject this field.

The accepted decision history retains the reference, creates a different Defect and leaves the prior point/result/evidence unchanged. Continue through a new NORMAL plan, SUP approval and independent assignment/execution; source acceptance alone starts nothing. New FastTrack START on the previously confirmed scope remains blocked, so this field cannot bypass a completed reservation or renew the parent clock. No point entry is placed in a native RepairDecision FK. Corrections do not retrospectively rewrite this history.

## Counting and retention boundaries

A source, Defect, point, native item and NORMAL coordination group are different identities. Group `confirmedCount` counts only current, actually confirmed native member results; a later invalidation is reflected without removing member history. Point lists count point IDs, source lists count source IDs, and existing Defect statistics continue to count distinct Defect IDs. Linking multiple sources adds no Defect. No source acceptance, point replay or group retry is a second completed repair. There is no new claim that a point confirmation closed a Case, Report or native obligation, nor that it supplied verified metric geometry to older statistics. Unknown mapped quantities remain explicitly unknown/partial.

Retention inventory reads all actual FIELD source-evidence entries and point-evidence entries, including old submissions and corrected/rejected source histories. It does not limit references to the current association. Inventory is not deletion permission; existing policy/basis, holds and private readers remain required. No retention cleanup was performed in this task.
