# Drone registry — Supervisor Web and Operator Mobile

Owner scope confirmed 2026-12-03. Shared registry, no device/project/operator assignment, ownership filter or reservation. Selecting a device records the drone used to collect a dataset. This source update is NOT an Ubuntu deployment. Live checkpoint54e74bee has zero Drone rows; no row was provisioned/seeded in this task.

## Supervisor routes

All routes require a current Supervisor. Bearer and action-opted Web session cookie supported. For fetch use credentials:"include" with the same login origin/proxy. GET needs no CSRF; POST/PATCH cookie commands require X-CSRF-TOKEN from GET /api/v1/auth/web/csrf after login/current identity. Never attach invalid Authorization beside a cookie: it selects Bearer and is rejected.

| Method/path | Input | Result |
|---|---|---|
| GET /api/v1/drones | optional status; limit1–100(default25); opaque cursor |200 {items,nextCursor}|
| GET /api/v1/drones/{droneId} | resource ID |200 DTO + strong ETag|
| POST /api/v1/drones | serialNo, status, optional model/checklistVersion, reason; Idempotency-Key |201 DTO + Location + ETag; committed replay200 same DTO/version|
| PATCH /api/v1/drones/{droneId} | at least one model/checklistVersion/status; reason; Idempotency-Key + strong If-Match |200 DTO + new ETag; committed replay200 exact original outcome|

Statuses are **ACTIVE, MAINTENANCE, RETIRED** (existing enum1/2/3). There is no INACTIVE wire value. Any defined status may transition to another; registry has no reservation/business lock on a project. No DELETE endpoint. Serial is immutable after creation.

Example create:
```http
POST /api/v1/drones
Idempotency-Key: <persisted unique operation key>
X-CSRF-TOKEN: <current token, cookie transport only>
Content-Type: application/json

{"serialNo":" TEST-DRONE-001 ","model":"Synthetic test model","status":"ACTIVE","checklistVersion":"test-v1","reason":"Register test device"}
```
Illustrative DTO (replace version with actual response):
```json
{"id":"7af6316e-6267-4ef4-b8a0-8cf191df3723","serialNo":"TEST-DRONE-001","model":"Synthetic test model","status":"ACTIVE","checklistVersion":"test-v1","version":"<64 lowercase hex characters>"}
```
Serial trimmed,1–120 printable ASCII characters; case preserved, existing SQL unique index/collation remains authoritative for duplicate equivalence. Model optional max120Unicode; checklistVersion optional max50printableASCII. Reason trimmed1–1000. Request key1–150printable nonspaceASCII. Do not interpret serial as a real inventory identifier from this example. No sample data is a deploy catalog.

PATCH example:
```http
PATCH /api/v1/drones/<droneId>
Idempotency-Key: <new persisted operation key>
If-Match: "<version from latest drone GET>"
X-CSRF-TOKEN: <current cookie CSRF>
Content-Type: application/json

{"status":"MAINTENANCE","model":null,"reason":"Device sent for inspection"}
```
Omitted fields stay unchanged. Explicit null clears model/checklistVersion. Null status invalid. At least one mutable field required; reason required for every accepted edit (including status transitions). Unknown fields, including serialNo/projectId/ownership, rejected. Null/whitespace optional metadata normalize to null. Model/checklist updates and status update commit together.

## Version, replay and pagination

Version follows the existing catalog administration convention: SHA256 of persisted device state AND a durable generation from append-only drone.registry.v1 audit records. Each accepted write appends one audit; even restoring previous metadata changes generation/version. Legacy seeded devices start generation0; no timestamp fabricated, no migration/backfill, no temporary in-memory metadata version. Audit before/after, actor/time/reason and receipt commit atomically. Registry updates lock the current row until commit and compare the actual current version; concurrent stale writer fails. Audit rows supporting generation are immutable history and must remain retained; any future audit-retention design must preserve a durable generation before pruning them.

If-Match is exactly quoted64lowercasehex; no wildcard/multiple/weak W/ validators. Do not strip W/ and claim the original validator was strong. FE/proxy must preserve strong ETag semantics; this API does not weaken If-Match for Vercel transformations. Timeout retry uses SAME key/body/If-Match. Replay returns original resource/body/version, even after later edits, without another write/audit; current Supervisor authority is checked again. Reconcile with GET before a genuinely new edit. A new edit after conflict uses the newly read version and a new key after user confirmation.

List order: SQL uniqueidentifier ID ascending, stable keyset; cursor encrypted/authenticated and bound to actor+status filter. Keep same filter while continuing, use nextCursor unmodified, stop at null. Empty list200 items[], nextCursor null. Not a frozen registry snapshot: concurrent status changes may change membership of pages; reload from first page when refreshing. No projectId filter. GET detail/list private,no-store.

## Errors (ProblemDetails.code + correlationId)

| HTTP | Code / handling |
|---|---|
|400|validation_error: payload/status/length/extra field, query/cursor, malformed or weak If-Match|
|401|auth_unauthorized: missing/invalid/expired/revoked session or Bearer; reauthenticate normally|
|403|access_forbidden: current role not Supervisor; csrf_failed for cookie mutation missing/invalid CSRF|
|404|not_found: drone does not exist|
|409|drone_serial_conflict: unique serial already registered|
|409|idempotency_key_reused: same operation key different canonical payload/version|
|409|concurrency_conflict: stale current drone version; GET then user confirmation|
|428|precondition_required: missing Idempotency-Key or update If-Match|

Model-binding failures use the repo's existing validation ProblemDetails. All other endpoints' errors unchanged. No production permission/session/mustChangePassword bypass.

## Operator flow unchanged

1. Use assigned taskId from existing task collection. GET /api/v1/survey-tasks/{taskId}/eligible-drones?limit=25 (Bearer Operator) checks current assignment and project membership before listing.
2. Select items[].id from global ACTIVE registry; no device assignment API and no project ownership. Empty list means no currently available registry rows on that instance, not automatically auth success if another response failed: distinguish200empty from401/403/404/parse errors.
3. Submit dataset with that deviceId and existing task If-Match/Idempotency-Key/file/scope/telemetry contract. New submit rechecks ACTIVE in the transaction; status row shared lock held until commit serializes against registry update lock. If maintenance/retired wins first, new submit is rejected by existing422survey_validation_failed contract. If submit wins first, it commits and the later status update does not rewrite history.
4. Existing committed dataset replay and historical device IDs remain valid under current actor/project/task authority. A later maintenance/retired status does not delete files, dataset or audit history. Retry unknown submission result with exact original request; do not silently pick a different drone.

## Release and verification boundary

No schema change/migration. Only deploy this source in a separately approved release. No Ubuntu restart, config/data write, migration or new drone performed in this task. Supervisor can use the new API on Ubuntu AFTER that release to enter an authorized real/test serial. Mobile does not need a new ownership step.

Focused HTTP through TestServer uses isolated real SQL Server; storage in existing survey flow is its existing test double (no real flight/video player). Final report/spec records actual counts, concurrency and regression checks. Local BE verification is not Supervisor UI/Mobile or Ubuntu acceptance.
