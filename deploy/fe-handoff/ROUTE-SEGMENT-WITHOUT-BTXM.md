# Route / SegmentSet không BTXM — Giai đoạn A

Ngày cập nhật: 12/12/2026 (Asia/Ho_Chi_Minh). Baseline khảo sát: `d029cd120fa5cd2c98e6b5a1c1cccd05c277ceff`. Tài liệu này đi cùng commit triển khai A; các checkpoint trước nằm trong [báo cáo](../../planning/development/BTXM-REMOVAL-ASSESSMENT.md), mục 1–11. Không dùng tài liệu này làm bằng chứng runtime Ubuntu hoặc nghiệm thu Web/Android.

## Quyết định và phạm vi

`TARGET_CONFIRMED`: dự án mới đi theo **tim tuyến → widthProfile theo khoảng → PM trình → SUP xác nhận → PM công bố SegmentSet → Drone/FIELD/repair**. Bỏ bước tạo mới layout/slab/joint/as-built và Pavement GeometryMapPublication trong UI mới. Giữ bề rộng tuyến và công bố SegmentSet.

Giai đoạn A giữ nguyên writer/reader BTXM, entity/FK, source-file retention, canonical bytes/hash, signed protocol và receipt của hồ sơ cũ. Chưa có cutoff hoặc migration xóa bảng. FE giữ reader và pending legacy commands; không đổi ID mapPublication thành SegmentSet, không rewrite queue/snapshot lịch sử.

## Contract theo actor

Các đường dẫn tương đối bên dưới nằm sau `/api/v1/projects/{projectId}`. ID/version phải lấy từ response nguồn, không dùng ID giả. Xem [controller geometry](../../RoadGuardSystem.API/Controllers/GeometryWorkflowController.cs), [DTO](../../RoadGuardSystem.DTOs/Projects/GeometryWorkflowDtos.cs), [service/authority](../../RoadGuardSystem.Services/Implementations/Projects/GeometryWorkflowService.cs).

| Actor / thao tác | Method và path | Kết quả chính |
|---|---|---|
| SUP tạo project | `POST /api/v1/projects/handover-upload-intents`, upload; `POST /api/v1/projects` | Handover VERIFIED; project có primary PM và CRS |
| PM nhập tuyến | `POST road-geometry-drafts` | 201 draft, Location, ETag |
| PM đọc/sửa draft | `GET` / `PUT road-geometry-drafts/{draftId}` | 200; sửa chỉ DRAFT/REJECTED và đúng review guard |
| PM preview | `POST road-geometry-drafts/{draftId}/preview` | 200 metric preview |
| PM trình | `POST road-geometry-drafts/{draftId}/submit` | 201, dossier/version được pin |
| PM/SUP đọc dossier | `GET road-geometry-submission` | 200 vòng đang mở; nếu không có, hồ sơ đã xác nhận của tuyến hiện hành |
| SUP yêu cầu sửa | `POST road-geometry-drafts/{draftId}/reject` | 200 REJECTED, reason, giữ review history |
| SUP xác nhận | `POST road-geometry-drafts/{draftId}/confirm` | 201 routeVersionId, roadSectionId, widthProfile, geometryHash |
| PM sửa bề rộng sau confirm | `POST road-sections/{roadSectionId}/geometry-drafts` | Draft mới gắn đúng tuyến; submit/review/confirm lại; pin/hash cũ giữ nguyên |
| PM preview/create set | `POST road-sections/{roadSectionId}/versions/{routeVersionId}/segment-sets[/preview]` | Preview 200 / create 201 |
| PM edit/read set | `PUT` / `GET .../segment-sets/{setId}` | 200, resource ETag |
| PM publish set | `POST .../segment-sets/{setId}/publish` | 200; đúng expectedPublishedSetId; set cũ SUPERSEDED |
| PM/SUP, Operator có assignment | `GET geometry-package?routeVersionId=...&segmentSetId=...` | `anh01.geometry.v1`, route/set/CRS/width/hash |
| Crew có task/quyền hiện tại | `GET field-inspection-tasks/{taskId}/geometry` | Geometry đúng pin của task, không cần quyền quản trị |

Chỉ một dossier SUBMITTED/REJECTED được mở trong project. CONFIRMED không được sửa trực tiếp. Tạo draft không scoped sau confirm vẫn bị chặn; đường revision mới phải chỉ rõ tuyến đã được xác nhận. SUP confirm revision phải gửi `expectedCurrentVersionId` thực tế. Road-section writer cũ vẫn không được bypass review.

### Header, session, retry

- Bearer dùng current session/authority; Web Cookie chỉ trên endpoint opt-in. Cookie mutation cần `X-CSRF-TOKEN` từ `/api/v1/auth/web/csrf`; không bỏ Secure/HttpOnly/CSRF. Invalid Authorization không phải lý do fallback cookie.
- Geometry mutations yêu cầu `Idempotency-Key`; update/submit/reject/confirm/edit/publish dùng strong `If-Match` từ resource tương ứng. Giữ nguyên dấu quote. Không bỏ `W/`, không tự dùng geometryHash thay ETag.
- Retry timeout giữ nguyên key/body/version. Receipt replay không tạo effect mới và vẫn kiểm quyền hiện tại. Thay nội dung dùng command mới sau khi xử lý conflict.
- Draft/set rowversion, route view ETag, package ETag, geometryHash và publication contentHash là các giá trị khác nhau.
- Geometry: thiếu key/precondition `428 validation_error`; stale `412 concurrency_conflict`; key khác body `409 duplicate_request`; width lỗi `422 geometry_validation_failed`, segment lỗi `422 segment_validation_failed`; locked `409 road_geometry_submission_locked`, competing submit `409 road_geometry_submission_exists`; wrong current route `409 road_section_concurrency_conflict`; publish race `409 segment_publication_conflict`; source không tồn tại `404 road_section_version_not_found` / `segment_set_not_found`. ProblemDetails có code/correlationId theo middleware hiện hành. Không áp các code này sang mọi FIELD/repair operation.

### Ví dụ hình học tổng hợp

Không phải tọa độ khảo sát hoặc tài liệu thi công thật. Project phải có CRS tương thích; native route giữ profile/topology/calibration của nguồn.

```json
{
  "sourceKind":"COORDINATES", "sourceCrs":32648,
  "stationOriginMeters":1000, "changeReason":"Thiết lập hồ sơ tuyến",
  "coordinates":[{"x":500000,"y":1100000},{"x":501000,"y":1100000}],
  "sourceFileId":null, "trackIndex":null, "trackSegmentIndex":null,
  "widthProfile":[
    {"fromOffsetMeters":0,"toOffsetMeters":400,"widthMeters":7},
    {"fromOffsetMeters":400,"toOffsetMeters":1000,"widthMeters":8}
  ],
  "surveyWidthMeters":10, "roadCode":"R-NEW", "roadName":"Tuyến mới"
}
```

Khoảng bề rộng phủ liên tục chiều dài tuyến, không gap/overlap, width phải hợp lệ và không vượt surveyWidth. Preview/GET và confirmed route giữ giá trị này; publish set không chỉnh width/hash route.

Submit không cần body. Confirm ví dụ shape: `{"expectedCurrentVersionId":null,"effectiveFrom":"2026-12-13T00:00:00Z","reason":"Xác nhận hồ sơ"}`. Null chỉ cho version đầu. Create set: `{"targetLengthMeters":250,"remainderMode":"KEEP"}`. Publish: `{"expectedPublishedSetId":null,"reason":"Công bố"}`; thay set phải gửi đúng ID published hiện tại.

Response package giữ `schemaVersion`, `projectId`, `route` (routeVersionId/CRS/widthProfile/geometryHash/geometry), `segmentSet` (id/status/segments/version), cùng các field thật khác. Dùng runtime/OpenAPI cho DTO đầy đủ; không cắt field rồi coi đó là schema mới.

### FIELD / repair / offline

[FIELD DTO](../../RoadGuardSystem.DTOs/Inspections/FieldInspectionWorkflowDtos.cs), [controller](../../RoadGuardSystem.API/Controllers/FieldInspectionWorkflowController.cs), [repair frame producer](../../RoadGuardSystem.Repositories/Implementations/Repairs/RepairWorkflowRepository.FormalScope.cs), [offline DTO](../../RoadGuardSystem.DTOs/Offline/OfflineWorkflowDtos.cs).

- Tạo FIELD từ Defect/source/version hợp lệ; giữ `routeVersionId`, `segmentSetId` đúng nguồn PUBLISHED. Hồ sơ mới gửi `layoutRevisionId`, `slabId`, `mapPublicationId` null theo DTO; giữ profile CRS đúng nguồn. Không thay null bằng Guid.Empty/chuỗi rỗng.
- Crew accept → start → submissions; PM reviews CONFIRM/SUPPLEMENT/REJECT. Không có generic FIELD finish được thêm trong A. Bổ sung giữ parentSubmissionId và review/receiving ACK theo workflow, không reset lineage/clock.
- Proof theo segment: `{"kind":"POSITION_CHECKLIST","checklist":"SEGMENT_MARKINGS_CONFIRMED","observedSegmentId":"<ID từ task geometry>","observedChainageMeters":25}`. Đây là shape minh họa, placeholder không gửi nguyên văn. `25` là **offset mét trong tuyến**, phải thuộc segment, không phải station label cộng stationOrigin. Route checklist dùng `observedRouteVersionId` đúng pin. GPS-only không tự thành authority.
- FIELD thường thiếu evidence còn INCOMPLETE và không CONFIRM được. Signed DEFECT_NOT_OBSERVED/SITE_INACCESSIBLE không ảnh/số đo vẫn INCOMPLETE, không đóng Case/Defect.
- Repair package/formal scope, source, policy/assessment, handover+coverage, assignment, execution START/FINISH, AFTER VERIFIED/binding, attempts/review/final giữ nguyên. `h4-frame-v1` tiếp tục serialize cả null keys; không đổi hash format.
- Full signed FastTrack dùng nhánh `FastTrackOfflineAcceptance` hiện hành khi đủ căn cứ; ACCEPT kết quả không xác nhận ngược giờ vật lý. `originalTimeVerified=false`, compliance `NOT_VERIFIED` được giữ. Durable ACK đơn lẻ không đủ ACCEPT.
- Snapshot/grant/schema v1/v2, actor/device, signature/hash, authority/window, source version, dependency, replay giữ nguyên; pending legacy commands giữ nguyên bytes/pins. GPS cảnh báo theo khoảng cách thực: dưới 100m WITHIN_THRESHOLD; **>=100m OUTSIDE_THRESHOLD**; thiếu nguồn/không so sánh được giữ NOT_COMPARABLE. Warning gắn đúng submission/revision.

Consumer source chỉ đọc: Mobile local `D:/DO_AN/FE_Drone_Mobile`, branch `main`, SHA `0c2ce0982d8b59d4f0c94f23b971d7f857885886` (commit 12/12/2026 15:03:59 +07:00), có WIP package-lock.json được giữ nguyên. `src/api/crewApi.ts:72`, `src/utils/crew-position-proof.ts:4`, `src/components/crew/CrewTaskMap.tsx` và `CrewTaskFacts.tsx:79` dùng route/segments/CRS/pin cho Crew; search widthProfile chỉ thấy DTO Operator trong `src/api/droneApi.ts:120`. Chưa thấy caller Crew cần width/mặt đường nên A không thêm projection thừa hoặc mở quyền package quản trị. Đây là source local, chưa xác nhận remote/app đang chạy; nhu cầu hiển thị mặt đường mới và nghiệm thu client phải do FE/Mobile kiểm tiếp.

### Drone / AI

PM tạo `POST survey-tasks`; Operator accept tại `/api/v1/survey-tasks/{id}/accept`, đọc package theo assignment, chọn ACTIVE từ `eligible-drones` rồi submit datasets. Registry dùng chung, không có bước gán Drone cho project. Video/SRT: upload create → signed PUT giữ nguyên URI/headers → complete → worker VERIFIED → dataset source binding. Storage PUT không gửi cookie/Bearer/CSRF API.

AI inference và GPS admission chỉ được PASS khi có runtime/model/input phù hợp và pipeline thật. Fixture này không dùng fake inference, không gán GPS Drone thành defect location, không đổi TEST_ONLY thành REAL_SOURCE. Nhánh FIELD/repair dùng retained Reporter source tổng hợp riêng; không gọi đó là cùng lineage Drone→AI→repair.

## Fixture TCP persistent và ownership

Tái sử dụng [hướng dẫn Mobile fixture](../mobile-signed/README.md), thêm action `RouteSegment`. Chọn thư mục private mới ngoài Git và hai port trống, không dùng state Android đang có. Khi đổi migration/catalog, cần state mới, không xóa seed marker hoặc reset DB cũ.

```powershell
./scripts/Mobile-SignedFixture.ps1 -Action Start -StateDirectory D:/RoadGuard-private/route-a -ApiPort 18339 -StoragePort 19339
./scripts/Mobile-SignedFixture.ps1 -Action RouteSegment -StateDirectory D:/RoadGuard-private/route-a -CaseSet route-a-001
# Tạo project/cases mới sau khi bộ cũ đã tiêu thụ; không reset lịch sử:
./scripts/Mobile-SignedFixture.ps1 -Action RouteSegment -StateDirectory D:/RoadGuard-private/route-a -CaseSet route-a-002
# Cleanup riêng, chỉ khi không còn cần bộ fixture này:
./scripts/Mobile-SignedFixture.ps1 -Action Cleanup -StateDirectory D:/RoadGuard-private/route-a
```

API host `http://127.0.0.1:18339/api/v1`, emulator `http://10.0.2.2:18339/api/v1`, signed storage `http://10.0.2.2:19339`. Dùng port thực từ owner/manifest. CLI socket đi qua host.docker.internal nhưng giữ URI/Host/path/query đã ký; chưa chứng minh Android network.

Start chuẩn bị ba app cases chưa tiêu thụ. RouteSegment dùng journal/project/cases riêng, không ăn các task đó. Journal giữ command/key/body/version trước HTTP để retry cùng lineage. Credentials và CLI private keys nằm ngoài Git trong state/owned volume; app tự giữ private key của mình. `manifest.json` và `last-http-checks.json` không chứa token/signature/signed URL. Không gửi `accounts.private.json`, config, keys hoặc private journal vào nhóm.

Seed hạ tầng: catalog actors, membership Crew/Operator, synthetic DefectType. Project/handover/tuyến/set và mutations sau đó đi qua API. Retained Reporter/Case ban đầu là fixture insertion được ghi rõ; ảnh tham chiếu đã upload/VERIFIED thật, PM KEEP_NEW qua API. Coverage REAL_SOURCE ở đây là source-linked fixture tổng hợp được cho phép local, không chứng minh tính xác thực tài liệu ngoài đời, không promote TEST_ONLY. Legacy được tạo trong **project khác**; zero pavement chỉ kiểm đúng project mới.

## Migration và phát hành

Migration mới `20261212154605_RouteGeometryRevisionSubmissions` chỉ đổi filtered unique index `UX_RoadGeometryDrafts_ProjectSubmission` từ mọi SubmittedAt sang SUBMITTED/REJECTED. Không drop bảng/cột, không chuyển/xóa pin hoặc review history. Migration index này không đổi FK/trigger/retention.

Phải áp migration trong **lượt phát hành riêng đã được cho phép**, cùng source mới; bản cũ không hỗ trợ nhiều confirmed dossiers. Down chỉ an toàn khi mỗi project có tối đa một SubmittedAt; nếu đã có nhiều hồ sơ, SQL error **53281** chặn trước khi đổi index. Không xóa lịch sử để downgrade, không restore DB làm mất dữ liệu mới; ưu tiên forward recovery. Chưa áp lên Ubuntu trong task này.

Migration thứ hai `20261212163032_LegacySlabSnapshotCompatibility` sửa reader expression trong trigger `TR_FieldInspectionTasks_H3Scope`: nhận snapshot `Slabs/Key` của writer hiện hành và `slabs/key` lịch sử, không rewrite JSON/contentHash. Các điều kiện source, project/route/set/layout/map/profile và write-once vẫn giữ. Dạng root/key mâu thuẫn không được cấp quyền pin. Migration dừng với **53283** nếu trigger thực tế không có expression đã biết; Down dừng **53282** nếu FIELD history đang cần reader mới. Không gỡ guard hoặc sửa applied migration cũ. Cần state fixture mới với catalog migration mới; không xóa marker của state cũ để tái dùng.

## Gate và bàn giao client

Các kiểm tập trung có thể chạy lại (PowerShell 7, Docker, image MinIO pinned từ hướng dẫn fixture; chọn ResultsPath mới để không trộn lượt):

```powershell
$env:RG_MINIO_IMAGE = 'roadguard-ci/minio:source-pinned'
$env:RG_TEST_UNICODE_FONT = 'C:/Windows/Fonts/arial.ttf' # Linux: đặt đường dẫn font Unicode thật của máy test.
$unit = 'FullyQualifiedName~Anh01Geometry|FullyQualifiedName~H2GeometryMap|FullyQualifiedName~FieldLocationComparison|FullyQualifiedName~H5OfflineCanonical|FullyQualifiedName~H5OfflineCrypto|FullyQualifiedName~H5OfflineHistoricalReplay|FullyQualifiedName~H5OfflineRepairResourcePin|FullyQualifiedName~FastTrackOffline|FullyQualifiedName~FastTrackTimeReconciliation|FullyQualifiedName~FormalRepairScope|FullyQualifiedName~AiVideoTelemetry|FullyQualifiedName~AiVideoSrtExtractor|FullyQualifiedName~AiVideoCoordinator'
$api = 'FullyQualifiedName~GeometrySubmissionHttpTests|FullyQualifiedName~Anh01GeometryWorkflowTests|FullyQualifiedName~Anh01LegacyGeometryCorrectionTests|FullyQualifiedName~FieldEvidenceLocationHttpTests|FullyQualifiedName~H5OfflinePositiveHttpTests|FullyQualifiedName~H5OfflineHttpAdmissionTests|FullyQualifiedName~TemporarySafetyObligationHttpTests|FullyQualifiedName~CloseoutNormalJourneyHttpTests.PopulatedCollectionsFollowActualNormalProposalApprovalAssignmentAndCurrentAuthority|FullyQualifiedName~CloseoutNormalJourneyHttpTests.SignedOfflineEvidenceReviewRequiresExplicitBasisAndNormalSupervisorFinal'
$sql = 'FullyQualifiedName~RouteGeometryRevisionMigrationTests|FullyQualifiedName~LegacySlabSnapshotMigrationTests|FullyQualifiedName~H4RepairProducingAdmissionSqlTests|FullyQualifiedName~H2PavementWorkflowSqlTests|FullyQualifiedName~H5OfflineCanonicalRegistrySqlTests|FullyQualifiedName~SandboxSyntheticSeedTests.CanonicalBootstrapIsAcceptedWithoutChangingRolesOrConcurrencyStamps|FullyQualifiedName~SandboxSyntheticSeedTests.RuntimeSchemaAndExtendedPropertyRollbackGate'
dotnet test tests/RoadGuardSystem.UnitTests/RoadGuardSystem.UnitTests.csproj --filter $unit --logger 'trx;LogFileName=unit.trx' --results-directory artifacts/route-a-check/unit
dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj --filter $api --logger 'trx;LogFileName=api.trx' --results-directory artifacts/route-a-check/api
dotnet test tests/RoadGuardSystem.IntegrationTests/RoadGuardSystem.IntegrationTests.csproj --filter $sql --logger 'trx;LogFileName=sql.trx' --results-directory artifacts/route-a-check/sql
./tests/CI/Verify-TestResults.ps1 -ResultsPath artifacts/route-a-check
```

Mỗi lệnh test phải exit 0; không dùng TRX cũ/giả hoặc cộng trùng lượt. Source/discovery/lane checks xem `tests/CI/Verify-LaneDiscovery.ps1`, `Verify-SqlLaneDiscovery.ps1` và ma trận evidence của A. Các lệnh này không thay cho HTTP TCP journey hoặc nghiệm thu app.

Kết quả thực chạy và đường dẫn bằng chứng được ghi ở mục 12 của báo cáo; phân biệt TCP/SQL/MinIO, TestServer, unit, AI, Web và Android. Các con số khảo sát cũ không là lượt test A.

`CURRENT_VERIFIED` local: **212 unit + 30 API + 56 SQL = 298 unique pass**, 0 skip; discovery 1917 API / 919 SQL khớp manifest. Journey Kestrel/SQL/MinIO `route-a-final-001` đã hoàn tất, kể cả retry qua checkpoint không reset data. Project mới `552ad2e4-7042-4744-84d8-c14e8f4c91f3` giữ **0 layout / 0 map / 0 source-reference ở 7 mốc**; legacy project khác giữ snapshot/hash/pin/retention, proof sai tấm INCOMPLETE và đúng tấm READY. AI thật vẫn BLOCKED; không phải Web/Android PASS. API DLL không đổi khi chỉnh expectation replay cuối của tool.

Fixture đã kiểm ở `D:/RoadGuard-private/route-segment-a-20261212-v2`: host API `http://127.0.0.1:18340/api/v1`, emulator `http://10.0.2.2:18340/api/v1`, signed storage `http://10.0.2.2:19340`. Public manifest/HTTP checks nằm trong state; credential mở riêng từ accounts.private.json tại máy đó, không gửi vào nhóm. RouteSegment đã tiêu thụ các case kiểm của nó; dùng caseSet mới để chạy lượt integration khác, không reset DB. Start's `initial` app cases còn riêng, chưa được RouteSegment sử dụng. Source consumer và Android network/app vẫn cần nghiệm thu riêng.

FE có thể triển khai luồng tạo mới route/width/review/SegmentSet và gỡ bước tạo Pavement khỏi luồng đó; giữ legacy viewer/pending writes, width và publish set. Mobile cần retest task geometry null pins, route/segment proof/offset, evidence/observations, signed retry/import, history và cảnh báo GPS đúng revision. Chưa nghiệm thu Web/Android, chưa duyệt B/C; AI thật chờ dependency được cấp. Writer BTXM chưa đóng, không suy rằng BE đã cấm mọi client cũ tạo BTXM.

Tin soạn sẵn, chưa gửi:

> BE Giai đoạn A dùng route + widthProfile đã SUP xác nhận + SegmentSet PUBLISHED cho dự án mới, không cần tạo tấm/as-built/Pavement map. FE giữ width và publish set, chuyển geometry theo route/set; Crew đọc task geometry, null BTXM pins theo hồ sơ mới. Giữ reader, queue/snapshot/hash/pin cũ. Xem handoff ROUTE-SEGMENT-WITHOUT-BTXM.md và ma trận bằng chứng; chưa nghiệm thu Web/Android hoặc rollout Ubuntu, AI thật có gate riêng.
