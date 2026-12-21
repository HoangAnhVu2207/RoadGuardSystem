# Persistent Android Signed FIELD / Fast Track fixture

Local-only tooling. This does not deploy to Ubuntu, operate an existing Docker stack or change production guards. The API is real Kestrel HTTP in Docker, with a private SQL database, MinIO bucket, Mailpit, key ring and named volumes. Resources persist until explicit ownership-checked cleanup.

For the route/width/SegmentSet journey with no new Pavement records, use **RouteSegment** from [the Phase A handoff](../fe-handoff/ROUTE-SEGMENT-WITHOUT-BTXM.md). It uses a separate case-set journal/project and leaves Start's Android cases unconsumed. Legacy compatibility is exercised in a different project. This revision includes the additive review-index migration `20261212154605_RouteGeometryRevisionSubmissions`; use a new StateDirectory when coming from an older seeded schema. The current sandbox catalog covers 210 SQL tables; the migration changes an index, not that table count.

## Start

Use Docker Desktop with Linux containers, PowerShell 7, Git, and enough memory for SQL/API/MinIO (the tested Docker engine had about 7.6 GiB). Work from the commit containing this directory. Never point this Compose at an existing project name or copy another stack's state/config into it.

If the approved pinned MinIO image is not present, build it using the existing repository recipe:

```powershell
docker build -f deploy/fe-handoff/Dockerfile.Minio -t roadguard-ci/minio:source-pinned .
./scripts/Mobile-SignedFixture.ps1 -Action Start -StateDirectory D:/RoadGuard-private/mobile-signed
```

The path is an example **on the developer's own machine**, not a shared server path. Choose an ordinary directory outside every Git checkout. Windows ACL is restricted to the current user before credentials are written. API/storage ports default to **18194/19194**, bound only to host loopback; SQL and Mailpit have no host ports. Choose free ports at initial creation using `-ApiPort`/`-StoragePort`; existing ports cannot silently change. Initialization refuses incomplete private state or another owner. A named writer lock prevents competing helpers.

When changing to a revision with a different migration/catalog schema, create a **new StateDirectory and free ports**. This profile does not upgrade the immutable sandbox seed marker of an existing database. Do not use `Start` on an older seeded state to cross that boundary: application startup can apply migrations before seed compatibility is checked, then refuse the old marker. Preserve that database and its private state; never clear its marker, reset it, relabel provenance or reuse consumed app cases to work around the refusal. The Field Discovery integration adds four tables in `20261206200357_CrewFieldDiscovery`; its refreshed catalog is verified against 208 actual SQL tables. This is separate from adding a new case set within an already compatible fixture.

| Client | Base URL |
|---|---|
| Host API tooling | `http://127.0.0.1:18194/api/v1` |
| Standard Android Emulator API | `http://10.0.2.2:18194/api/v1` |
| Android Emulator signed storage | `http://10.0.2.2:19194` |

Use the actual chosen ports from `manifest.json`. `10.0.2.2` is the standard emulator's host alias; it is not a public or physical-phone address. This profile does not expose LAN ports and does not support a physical device without a separate network design. The Android debug build must explicitly permit local cleartext HTTP; do not weaken the release app's network policy. Native Mobile does not use browser CORS. Do not replace the host, path, query or headers of a signed URL after signing.

## Outputs and credentials

The selected host state directory contains:

- `owner.json`: non-secret owner/project/build source SHA and source-tree fingerprint.
- `manifest.json`: non-secret actor IDs/roles/emails, project/road/route/set, task/package/item/policy/assessment IDs, source/mapping versions, current task/eligibility and signed smoke receipts. Reload it with Status rather than treating old versions as current.
- `last-http-checks.json`: status/code/correlation IDs and storage checks, with no capability URL or credentials.
- `accounts.private.json`: randomly generated local-only passwords, separate from the public manifest. Open locally; never attach it to Git, CI logs, public handoff or chat.

Internal SQL/MinIO secrets stay in the private state volume. The fixture's CLI smoke client has its own signing key in the private progress volume for crash recovery. **The app generates and retains its own private key**; register only the app public keys, get a fresh snapshot and use that app device registration. Do not copy the CLI key to Android. Authentication credentials/tokens are not in `manifest.json`.

## Case sets and replay

Start prepares `initial` without consuming its signed operations:

- DEFECT_NOT_OBSERVED task: MEASURE_ONLY/PRE_MEASUREMENT, accepted by Crew A, available for FIELD_START + image-free signed observation.
- SITE_INACCESSIBLE task: same, separate source/task.
- FAST_TRACK task: assigned/accepted, first FIELD start and assessment already committed, coverage confirmed, eligibility checked. **Task InProgress means FIELD has started; repair execution has not started.** The app tests a signed REPAIR_EXECUTION_START with the manifest's current firstStartOriginId/assessmentId and its own device/snapshot. It must not repeat FIELD_START to reset the entitlement clock.

```powershell
# Add fresh tasks, leaving previous tasks and history intact. Use a unique stable case-set name.
./scripts/Mobile-SignedFixture.ps1 -Action AddCases -StateDirectory D:/RoadGuard-private/mobile-signed -CaseSet android-round-002

# Independently create and consume a separate set through actual HTTP signed sync/replay/readback.
./scripts/Mobile-SignedFixture.ps1 -Action Smoke -StateDirectory D:/RoadGuard-private/mobile-signed -CaseSet cli-smoke-001

# Refresh current states/versions after app actions or lost responses; this does not create cases.
./scripts/Mobile-SignedFixture.ps1 -Action Status -StateDirectory D:/RoadGuard-private/mobile-signed
```

Same case-set name reuses the journal's frozen command/key/body/version and IDs. No automatic reset, state rewind or deadline extension. A new name creates independent Report/Defect/item/tasks at a disjoint road interval; source geometry is synthetic and has a 100 km interval for repeated local rounds. Create a fresh set when a positive operation consumes state or its original execution window expires. The original task is not regranted. PM/Supervisor/Crew retain ordinary current rights and exact binding guards.

Commands are journaled before sending; retries use the same Idempotency-Key and payload. Capabilities are never journaled. After a helper crash, do not improvise SQL changes: rerun the same action/name to use receipts and inspect Status. An incomplete storage operation can require a fresh case-set; the tool stops rather than marking a file VERIFIED. No global DB reset is needed. A failed handover creation is not retried under a changed payload: one journal-owned handover source is reused across sets and existing source mappings remain immutable.

## Provenance and producers

`tools/RoadGuardSystem.MobileFixture` validates the live SQL server name, generated DB name and database owner property before any bootstrap. It refuses pending migrations: only the existing opt-in local Handoff startup applies the repository migration chain and synthetic sandbox actor catalog to **this new owned database**. It does not run the ordinary Development Seeder against another DB.

Project/membership/metric geometry and Report/Case/KEEP_NEW lineage foundations are explicitly bootstrapped through domain/repository code inside this database. Report photo bytes are uploaded and VERIFIED first; no fake verified row is inserted. Policy draft/publish, package/proposal/assignment, FIELD accept/start, assessment, document attach, MAINTENANCE_BASIS upload, coverage confirmation, signed sync and receipt readback use the real HTTP API.

All image/PDF content is synthetic and named as such. The PDF explicitly says it is not a real handover or maintenance record. The local `REAL_SOURCE` mapping exercises the existing source-linked production guard with owner-authorized controlled local inputs; it is **not** external authenticity or field acceptance. No TEST_ONLY record or mapping is relabelled, and no source eligibility guard is changed. The app must not treat this local fixture as real project documentation. For a real project, obtain authorized handover and warranty/maintenance documents and use its actual workflow.

Coverage reads exact obligation scopeHash, handover source ID/version, verified MAINTENANCE_BASIS file ID/version and current aggregate ETag immediately before confirming. Do not use a generic DOCUMENT as a maintenance source. The handover is reused by its journal-produced file ID; arbitrary existing inventory is never selected.

The storage PUT probe uses the **unaltered** signed `http://10.0.2.2:<port>/...` URI. Inside Docker, its socket transport connects through `host.docker.internal` to the published host port while preserving the signed authority/Host/path/query. This proves MinIO accepts the signed authority and bytes over the published port; it does not prove Android's own DNS/network/player settings. Android retest remains required.

## Cleanup

```powershell
./scripts/Mobile-SignedFixture.ps1 -Action Cleanup -StateDirectory D:/RoadGuard-private/mobile-signed
```

Cleanup verifies both Compose project and unique owner labels of **all** selected containers/networks/volumes before deleting any. A conflicting owner stops cleanup. Start/other actions/Cleanup also refuse while a fixture helper is running, before recreating or removing anything. It removes only those owned resources, retains host evidence/credential files, images and other stacks, and is safe to retry. It does not run `down -v` against an existing stack. Explicit Cleanup destroys this fixture's DB/object data; do not use it to get new positive cases—use AddCases.

Tooling checks: `python -m unittest discover -s deploy/mobile-signed -p 'test_*.py' -v`; `./deploy/mobile-signed/Test-Ownership.ps1 -EvidenceDirectory <outside Git>` verifies conflicting-owner refusal, preservation of unrelated volumes, and repeat cleanup with disposable empty resources. Build and HTTP results are recorded in [the handoff](../fe-handoff/SIGNED-FIELD-VISIT-AND-FAST-TRACK.md).
