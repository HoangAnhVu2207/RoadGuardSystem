# Gửi Tùng — tích hợp Full Signed FastTrack và nghiệm thu theo chứng cứ

> Bổ sung 07/12/2026: START lần đầu đến sau hạn vẫn bị từ chối thực thi. Có luồng hồ sơ khai báo muộn tách riêng để Crew giải trình và PM disposition kết quả; xem [FAST-TRACK-LATE-CLAIMS.md](FAST-TRACK-LATE-CLAIMS.md). ACCEPTED_RESULT_ONLY không xác minh UTC, không hồi tố quyền hoặc đóng nghĩa vụ sửa chữa chính thức; cần phát hành/migration riêng.

Ngày soạn: **07/12/2026, giờ Việt Nam (UTC+07:00)**.

**Bổ sung V2 trong cùng ngày:** source ghim `ba42fe73` dưới đây là baseline V1. Bản mở rộng kế tiếp có `timeReconciliation` và `reconciledReview`, hỗ trợ mixed online/offline cùng signed FINISH sync muộn khi START đã được tiếp nhận hợp lệ trong hạn. Đọc mục 14 ở cuối file trước khi tích hợp; [contract V2](FAST-TRACK-TIME-RECONCILIATION.md) thay giới hạn “mixed chưa hỗ trợ” của V1. Không dùng SHA baseline để kết luận instance có V2.

Source BE đã push develop và fetch xác minh ở lượt triển khai:
**`ba42fe735bafbe5e1f97c4c4e815ce1db03873f3`**.

[Commit BE](https://github.com/HoangAnhVu2207/RoadGuardSystem/commit/ba42fe735bafbe5e1f97c4c4e815ce1db03873f3) · [CI của commit](https://github.com/HoangAnhVu2207/RoadGuardSystem/commit/ba42fe735bafbe5e1f97c4c4e815ce1db03873f3/checks)

**Đã push; chưa xác nhận CI mới. Chưa xác nhận bản này đang chạy trên Ubuntu. Chưa nghiệm thu Android/Web.** Tài liệu này mô tả contract của source trên; không dùng nó làm bằng chứng production đã cập nhật. Lượt soạn tài liệu không kiểm live, không deploy và không thay dữ liệu server.

## 1. BE đã xử lý gì

Trước đây, START/FINISH ký khi offline có thể đồng bộ thành công nhưng PM ACCEPT thường vẫn bị chặn vì chưa có nguồn xác minh giờ gốc. BE đã bổ sung đường **PM đánh giá và chấp nhận kết quả theo chứng cứ**, policy:

```text
FT_SIGNED_EVIDENCE_REVIEW_V1
```

Đường này kiểm lại hồ sơ signed, actor/device, assignment, membership, quyền hiện hành, snapshot/hash, evidence, coverage/policy và cửa sổ quyền gốc. Khi đủ điều kiện, PM xác nhận rõ hạn chế về thời gian rồi ACCEPT. Sau đó dùng final-confirmation FT hiện có.

Giờ gốc vẫn được giữ trung thực:

```json
{
  "originalTimeVerified": false,
  "executionTimeCompliance": "NOT_VERIFIED"
}
```

Signature, client clock, EXIF, Time Anchor hoặc thời điểm sync/review không trở thành chứng thực giờ thi công vật lý. Policy giải quyết **đường nghiệm thu kết quả**; chưa cung cấp nguồn chứng thực độc lập để kết luận tuân thủ thời gian thi công thực tế.

| Luồng | Cách xử lý |
| --- | --- |
| FT Hybrid có START/FINISH online theo workflow hiện có | Giữ ACCEPT hiện tại; không gửi policy Full Signed |
| FT có cả START và FINISH signed offline, chưa xác minh giờ gốc | Dùng policy mới khi BE trả `offlineReview.eligible: true` và PM đủ quyền |
| Mixed online/offline | Policy mới chưa áp dụng; không tự coi là Full Signed |
| NORMAL offline | Giữ `NORMAL_OFFLINE_EVIDENCE_V1` và workflow NORMAL; không dùng policy FT |
| FT từ delegated Field Discovery mới | Vẫn bắt buộc START online; policy này không bỏ guard đó |
| Signed visitObservation không ảnh/số đo | Vẫn có thể COMMITTED nhưng giữ INCOMPLETE; không tự hoàn tất Case/Defect |

## 2. Base URL, môi trường và transport

Các route dưới đây là đường dẫn đầy đủ, bắt đầu bằng `/api/v1`. Nếu client đã đặt Base URL kết thúc bằng `/api/v1`, chỉ nối phần sau prefix đó; tránh `/api/v1/api/v1`.

| Môi trường | API Base URL | Storage |
| --- | --- | --- |
| Stack evidence riêng trên máy BE | `http://127.0.0.1:18205/api/v1` | URL do BE cấp |
| Android Emulator tiêu chuẩn trên **cùng máy host stack** | `http://10.0.2.2:18205/api/v1` | Signed authority `http://10.0.2.2:19205` |
| Ubuntu public, sau khi phát hành đúng bản | `https://roadguardsystem.tail79aea8.ts.net/api/v1` | Dùng nguyên signed URL nhận từ instance đó; tài liệu này chưa kiểm endpoint storage live |

`10.0.2.2` trỏ về máy host emulator, không trỏ về máy BE từ máy Tùng và không phải địa chỉ dùng cho điện thoại thật. Muốn chạy trên máy Tùng, dựng fixture riêng theo mục 9. Profile local bind loopback, chưa cung cấp tuyến LAN cho máy thật. Chỉ Android debug cho phép HTTP local khi cần; không nới network policy của release app.

- Mobile native dùng Bearer theo phiên đăng nhập hiện hành. Không có yêu cầu browser CORS cho native app.
- Web dùng cookie phiên theo endpoint opt-in hiện có; GET không cần CSRF. POST cookie cần `X-CSRF-TOKEN` hợp lệ.
- Giữ session/current authority/mustChangePassword và phân quyền. Authorization header sai không được chữa bằng cách fallback cookie.
- Storage signed PUT dùng capability riêng: **không gửi Bearer/cookie/CSRF API**, không đổi host/port/path/query hoặc header đã ký. Sau complete phải đợi verifier trả VERIFIED; complete 202 chưa phải VERIFIED.

## 3. Readback để dựng UI

### 3.1 Crew đọc task

```http
GET /api/v1/projects/{projectId}/field-inspection-tasks/{taskId}
Authorization: Bearer <access-token-trong-bộ-nhớ>
```

Đọc:

```text
repairContext.itemVersion
repairContext.attempt.effectiveSubmissionId
repairContext.executionTime.fastTrack.offlineReview
```

`taskId` phải là task của current repair binding, không tự thay bằng nhiệm vụ cha hoặc task đã chuyển assignment. Task ETag và itemVersion là hai version khác nhau.

### 3.2 PM đọc item

```http
GET /api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}
```

Đọc `executionTime.fastTrack.offlineReview` và giữ **ETag của repair item** cho request review. Quyền PM theo trách nhiệm và duty hiện hành vẫn được kiểm; Supervisor không thay PM cho review FT.

Ví dụ **phần** `offlineReview` trước review:

```json
{
  "eligible": true,
  "missingReasons": [],
  "currentDecision": null
}
```

Ví dụ bị chặn:

```json
{
  "eligible": false,
  "missingReasons": ["fast_track_offline_original_window_conflict"],
  "currentDecision": null
}
```

UI cần phân biệt:

- `eligible` chỉ là preflight tại thời điểm GET; POST kiểm lại trong transaction.
- Chỉ cho PM review khi eligible, đúng current submission và còn quyền review. Crew được xem trạng thái trong scope của mình, không được gửi quyết định PM.
- Thiếu `offlineReview` có thể do phiên bản BE hoặc scope/readback; không mặc định là eligible hay tự thử force ACCEPT.
- `supportedWorkflow: "HYBRID"` giữ nghĩa đường FT không cần ngoại lệ; dùng `offlineReview` để xác định đường bổ sung mới.
- `timeReadiness: "INCOMPLETE"` hoặc `reconciliationAvailability: "NO_SUPPORTED_PROOF_SOURCE"` có thể vẫn còn sau ACCEPT theo chứng cứ. Chúng nói về nguồn thời gian, không phủ định quyết định nghiệm thu kết quả.

## 4. Request PM ACCEPT Full Signed

Không có endpoint review mới:

```http
POST /api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/attempts/reviews
Content-Type: application/json
Idempotency-Key: <UUID-ổn-định-cho-lần-gửi-này>
If-Match: "<repair-item-version>"
Authorization: Bearer <access-token-trong-bộ-nhớ>
```

Đối với Web cookie, dùng cookie phiên theo client hiện có và thêm `X-CSRF-TOKEN`; không sao chép token vào log. `If-Match` phải strong, lấy từ **item GET** hoặc đặt dấu ngoặc kép quanh `repairContext.itemVersion`. Không dùng task/upload/history ETag và không bỏ `W/` của weak ETag để giả strong.

```json
{
  "fieldSubmissionId": "<current-effective-submission-UUID>",
  "decision": "ACCEPT",
  "reason": "Đã đối chiếu hồ sơ sửa chữa, ảnh AFTER và căn cứ cấp quyền; chấp nhận kết quả với giờ thi công gốc chưa được xác minh.",
  "fastTrackOfflineAcceptance": {
    "basis": "FT_SIGNED_EVIDENCE_REVIEW_V1",
    "evidenceReviewed": true,
    "originalTimeUnverifiedAcknowledged": true,
    "afterEvidenceConfirmed": true,
    "authorizationWindowReviewed": true
  }
}
```

Các chuỗi trong dấu `<...>` là placeholder, cần thay bằng giá trị thật; không gửi nguyên ví dụ.

| Field | Yêu cầu tích hợp |
| --- | --- |
| `fieldSubmissionId` | Đúng current effective submission đã được intake; không dùng originId/attemptId hoặc revision cũ |
| `decision` | Chính xác `ACCEPT` khi dùng policy này |
| `reason` | Có ít nhất 10 ký tự chữ/số, tối đa 2000 ký tự; PM ghi lý do đối chiếu cụ thể |
| `basis` | Chính xác `FT_SIGNED_EVIDENCE_REVIEW_V1` |
| `evidenceReviewed` | PM đã xem/đối chiếu hồ sơ và chứng cứ |
| `originalTimeUnverifiedAcknowledged` | PM biết giờ gốc chưa xác minh và không suy ra tuân thủ thời gian |
| `afterEvidenceConfirmed` | PM đã đối chiếu chứng cứ AFTER của đúng hồ sơ |
| `authorizationWindowReviewed` | PM đã xem căn cứ/cửa sổ cấp quyền gốc |

Cả **4 boolean phải true**, do PM xác nhận tường minh sau khi xem nguồn. Không tự tick, không tự gửi policy sau mọi lỗi 409. Không gửi đồng thời `normalOfflineAcceptance`, không dùng cho SUPPLEMENT. Request có field ngoài contract bị validation theo conventions hiện có.

### 4.1 Response và retry

Review mới thành công trả **201**, response DTO hiện có:

```json
{
  "reviewId": "<review-UUID>",
  "itemId": "<item-UUID>",
  "submissionId": "<submission-UUID>",
  "decision": "ACCEPT",
  "receiptActivation": "<giá-trị-BE-trả-về>"
}
```

Response có ETag item mới. Không hard-code `receiptActivation` hoặc suy ra Case đã đóng từ field này.

- Item chuyển sang `Reviewed`; task nguồn được review theo workflow hiện có. Đọc lại item/task để cập nhật UI.
- Retry sau mất response dùng **cùng key, body và If-Match ban đầu**. Thành công đã commit replay **200**, cùng resource/body/version đã lưu, không thêm review/audit.
- Không đổi body rồi giữ key cũ. Khác body cùng key trả conflict.
- Replay vẫn kiểm quyền hiện tại; quyền đã mất có thể bị 403 dù lần trước thành công.
- Khi stale version, GET lại nguồn và version; để PM đối chiếu/xác nhận lại rồi tạo request/key mới. Không tự đổi ETag để lặp mutation.

## 5. Final-confirmation và lịch sử

Sau review, PM thực hiện FT final-confirmation hiện có bằng **item version mới nhất**, key mới cho thao tác final:

```http
POST /api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/final-confirmation
Content-Type: application/json
Idempotency-Key: <UUID-cho-final-confirmation>
If-Match: "<repair-item-version-mới-nhất>"
```

```json
{
  "reason": "Xác nhận kết quả theo hồ sơ đã được review; giữ ghi nhận thời gian gốc chưa xác minh."
}
```

Vẫn dùng Bearer PM hoặc Web cookie + CSRF. Khi đủ guard, item sang `Confirmed`. Không thêm Supervisor final cho FT; NORMAL vẫn có workflow riêng. Không tự gọi final ngay khi sync ACK, không tự hoàn tất Case/Defect trên client; đọc trạng thái BE và milestone có quyền hiện hành.

Sau ACCEPT, GET item/task cung cấp `offlineReview.currentDecision`. Ví dụ trích các field để hiển thị, **không phải toàn DTO**:

```json
{
  "basis": "FT_SIGNED_EVIDENCE_REVIEW_V1",
  "originalTimeVerified": false,
  "executionTimeCompliance": "NOT_VERIFIED"
}
```

DTO đầy đủ còn có review/actor/project/time/reason/confirmations; item/binding/task/assignment/attempt/intake/submission/hash; START/FINISH effect/hash/admission; authorization/eligibility/policy/coverage IDs; original window, server receipt times và evidence pins. Đọc theo contract, không tự tạo các source facts này.

```http
GET /api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/history
```

`attemptReviews[].fastTrackOfflineAcceptance` là quyết định lịch sử bất biến. Correction/reopen hoặc submission mới có thể làm `currentDecision` không còn hiệu lực và trả null; lịch sử cũ vẫn giữ. Không tái sử dụng quyết định cũ để chấp nhận revision mới. Dossier mới có facts theo snapshot; không sửa export cũ.

## 6. Điều kiện và giới hạn BE vẫn chặn

1. Đúng project/item/current binding/task/assignment, obligation còn phù hợp; PM và Crew còn quyền/membership hiện hành, policy/coverage chưa mất hiệu lực theo guard.
2. Item đang Submitted, chưa có current review; đúng current effective submission, lineage, revision và hash. Không review nhầm hồ sơ vừa được supplement.
3. Cả START và FINISH có durable signed source, actor/device/snapshot/envelope/canonical/hash đúng; original time là UNCERTAIN/null. Không dùng dữ liệu chỉ lưu local chưa commit.
4. Original authorization và first-start có nguồn hợp lệ; **server đã tiếp nhận cả START và FINISH trước original expiry**, trong cửa sổ gốc. Giờ khai báo phải nhất quán với nguồn và thứ tự.
5. PM có thể review sau khi cửa sổ đã hết hạn nếu admission ban đầu hợp lệ và nguồn/quyền hiện hành còn đạt. Điều này không kéo dài quyền thi công hoặc cho phép sync muộn ngoài cửa sổ bằng claimed time cũ.
6. Policy published/non-revoked, eligibility pin, location/checklist và REAL_SOURCE coverage khớp. TEST_ONLY vẫn không được thi công.
7. AFTER phải VERIFIED, đúng file version/checksum/owner/purpose/scope, lineage và `POST_REPAIR_CAPTURE`; không sửa DB để giả VERIFIED. Các nguồn BEFORE/AFTER được kiểm lại theo workflow.
8. Time metadata CONTRADICTORY/SOURCE_INVALID bị chặn. PM tick checkbox không thể chữa nguồn sai hoặc cấp quyền mới.

## 7. UI và phục hồi hồ sơ đã đồng bộ

Flow Crew:

1. Giữ private key của app; đăng ký public keys và lấy snapshot mới theo protocol hiện có.
2. Giữ originId, payload và dependency khi sync/retry. Không tạo START/FINISH mới để reset clock.
3. Tách trạng thái “đã đồng bộ bền vững” khỏi “đủ nguồn thời gian”, “được PM review” và “đã final”.
4. Upload AFTER qua signed URL gốc → complete → đợi VERIFIED → submission → intake theo workflow hiện có.
5. Reload task/readback. Khi hồ sơ đủ điều kiện, hiển thị chuyển PM đánh giá; không mở quyền PM cho Crew.

Flow PM:

1. Đọc item, current submission, ảnh/chứng cứ và căn cứ cấp quyền; lấy ETag mới.
2. Nếu `offlineReview.eligible: true`, hiển thị lý do cùng 4 xác nhận và cảnh báo về giờ gốc.
3. PM chủ động gửi ACCEPT policy mới; sau 201/200 đọc lại currentDecision/history.
4. PM thực hiện final-confirmation FT khi đủ điều kiện; giữ cảnh báo giờ gốc chưa xác minh.

Hồ sơ Full Signed đã COMMITTED từ trước không cần reset, đổi mode, backfill hoặc upload lại ảnh VERIFIED còn đủ nguồn. Dùng chính current effective submission để GET eligibility rồi review. Nếu nguồn/cửa sổ/quyền không đạt, giữ code chặn, xử lý đúng căn nguyên; chưa có nút force hoặc cơ chế tự hợp thức hóa mọi hồ sơ cũ.

Nội dung đề nghị hiển thị:

> Trước review: “Đã đồng bộ hồ sơ. Giờ thi công chưa được xác minh. PM có thể đánh giá kết quả theo chứng cứ nếu đủ điều kiện.”
>
> Sau review: “PM đã chấp nhận kết quả theo chứng cứ; thời gian thi công gốc chưa được xác minh.”

Không hiển thị “đã xác minh giờ START/FINISH”, “đạt thời hạn thi công” hoặc “đã đóng Case” chỉ từ ACK/ACCEPT policy.

## 8. HTTP errors và cách xử lý

ProblemDetails giữ `code` và `correlationId`. Dùng code, không parse nội dung message.

| HTTP/code | Xử lý |
| --- | --- |
| 400 `validation_error` | Kiểm body, basis, 4 xác nhận, reason, decision và policy không được gửi đồng thời |
| 401 | Xử lý đăng nhập/session hiện hành; không coi là lỗi source thời gian |
| 403 `access_forbidden`, `current_review_assignee_required`, `repair_binding_not_current` | Kiểm actor/quyền/duty/project/binding hiện hành; Web mutation kiểm CSRF |
| 404 `not_found`, `evidence_not_found` | Kiểm đúng ID và scope; không thay ID ngẫu nhiên để retry |
| 428 `precondition_required` | Kiểm header mutation theo contract |
| 409 `concurrency_conflict` | GET lại item/source; PM xác nhận lại trước request/key mới |
| 409 `idempotency_key_reused` | Key đã dùng với payload khác; kiểm journal/request, không lặp tự động |
| 409 `repair_review_source_insufficient` | ACCEPT thường hoặc nguồn review chưa đủ; không tự bật policy để vượt lỗi |
| 409 `fast_track_offline_review_not_applicable` | Sai mode/context; không gửi policy FT cho NORMAL |
| 409 `fast_track_offline_review_not_pending` | Đọc lại state/current review/submission; có thể thao tác đã được xử lý |
| 409 `fast_track_offline_binding_stale` | Đọc current binding, plan/checklist và quyền hiện hành |
| 409 `fast_track_offline_execution_source_required` | Cần đúng cả START/FINISH signed uncertain; không dùng cho Hybrid/mixed |
| 409 `fast_track_offline_signed_source_required` | Thiếu hoặc sai retained signed source; cần BE đối chiếu receipt/source |
| 409 `fast_track_offline_time_declaration_conflict` | Khai báo/thứ tự thời gian không khớp nguồn |
| 409 `fast_track_offline_time_metadata_conflict` | Metadata nguồn thời gian contradictory/invalid |
| 409 `fast_track_offline_authority_source_invalid` | Căn cứ authorization/first-start không hợp lệ |
| 409 `fast_track_offline_original_window_conflict` | Admission/khai báo không nằm trong cửa sổ gốc; không backdate/regrant |
| 409 `fast_track_offline_policy_stale` | Policy/hash/checklist không còn phù hợp |
| 409 `fast_track_offline_eligibility_source_invalid` | Eligibility pin không khớp nguồn hiện hành được yêu cầu |
| 409 `fast_track_offline_coverage_stale` | Coverage/source mapping không còn đạt |

Các code evidence/source khác hiện có vẫn có thể trả về, ví dụ `submission_lineage_conflict`, `repair_review_evidence_source_conflict`, `repair_review_evidence_not_ready`, `repair_review_after_evidence_required`. Không coi bảng là danh sách mọi lỗi toàn hệ thống.

## 9. Fixture Android local trên máy Tùng

Chạy tại checkout đúng commit ở đầu tài liệu, Docker Desktop Linux containers và PowerShell 7. Các lệnh sau tạo **môi trường local tổng hợp riêng**, có SQL/MinIO/API thật. Chọn state nằm ngoài mọi Git checkout và hai port trống. Không chạy lên Ubuntu hoặc trỏ vào DB/stack đang dùng.

```powershell
# Nếu approved image chưa có trên máy.
docker build -f deploy/fe-handoff/Dockerfile.Minio -t roadguard-ci/minio:source-pinned .

# Lần đầu: state mới và port trống. Ví dụ này dùng port mặc định của tool.
./scripts/Mobile-SignedFixture.ps1 -Action Start `
  -StateDirectory D:/RoadGuard-private/tung-ft-signed `
  -ApiPort 18194 -StoragePort 19194 -CaseSet android-round-001

# Sau khi app tiêu thụ state hoặc quyền cũ hết hạn: thêm bộ mới, không reset DB.
./scripts/Mobile-SignedFixture.ps1 -Action AddCases `
  -StateDirectory D:/RoadGuard-private/tung-ft-signed -CaseSet android-round-002

# Reload manifest/current state, không tạo case.
./scripts/Mobile-SignedFixture.ps1 -Action Status `
  -StateDirectory D:/RoadGuard-private/tung-ft-signed

# CLI tạo và chạy bộ proof riêng; không dùng tên bộ app còn cần test.
./scripts/Mobile-SignedFixture.ps1 -Action Journey `
  -StateDirectory D:/RoadGuard-private/tung-ft-signed -CaseSet cli-proof-001
```

Với port ví dụ: emulator API `http://10.0.2.2:18194/api/v1`, signed storage `http://10.0.2.2:19194`. Lấy giá trị thật từ manifest; không sửa signed authority sau khi ký.

- `manifest.json`: ID/role/project/task/package/item/version/source không chứa credential. Hai visitObservation và FAST_TRACK là các case riêng. Task InProgress có thể mới FIELD start, không có nghĩa repair execution đã start.
- `accounts.private.json`: credential local sinh riêng, mở trực tiếp trên máy; không gửi kèm file bàn giao, chat, Git hoặc log. Key CLI ở state riêng không phải key của app.
- App tự tạo/giữ private key, đăng ký public keys và xin snapshot mới. Không copy private key CLI sang app.
- `last-http-checks.json`: status/code/correlation và storage checks không chứa signed capability.
- Trùng case-set name dùng lại IDs/journal; không tự rewind. Dùng tên mới cho lần test tích cực mới.
- Khi đổi revision có migration/catalog khác, dùng **StateDirectory và port mới**. Không Start đè fixture schema cũ, xóa marker hoặc reset DB để vượt schema guard.
- Dữ liệu, ảnh/PDF và geometry là tổng hợp cô lập; fixture không chứng minh tài liệu thực địa thật đã được xác thực, không đổi TEST_ONLY thành nguồn hợp lệ.

Cleanup **chỉ khi đã chấp nhận bỏ dữ liệu fixture đó**, không dùng để tạo case mới:

```powershell
./scripts/Mobile-SignedFixture.ps1 -Action Cleanup `
  -StateDirectory D:/RoadGuard-private/tung-ft-signed
```

Lệnh kiểm ownership trước khi dọn; không dọn stack khác. Không chạy khi app vẫn cần dữ liệu. Script không thay thế thiết kế mạng riêng cho điện thoại thật.

## 10. Checklist Tùng retest

| Ca | Kết quả cần kiểm |
| --- | --- |
| Hai visitObservation không ảnh/số đo | Sync/replay đúng, giữ INCOMPLETE, không tự đóng Case/Defect |
| FT Hybrid | ACCEPT/replay cũ vẫn hoạt động; không cần policy mới |
| FT cả START/FINISH signed offline | COMMITTED bền vững, giờ gốc UNCERTAIN/null; AFTER VERIFIED, submission/intake đúng |
| ACCEPT thường trên Full Signed | Vẫn bị chặn khi thiếu verified original time |
| Readback eligible | PM/Crew đúng scope thấy field mới; GET không tạo mutation/audit |
| Policy mới | PM chủ động chọn 4 xác nhận + reason; 201, item Reviewed, ETag mới |
| Retry sau mất response | Cùng key/body/version → 200 cùng review/body/version; không duplicate |
| Key cũ đổi payload | Conflict; không tạo review mới |
| Stale version | 409, reload rồi yêu cầu PM đối chiếu lại |
| Sai basis/thiếu xác nhận/reason không đạt | 400, không ghi |
| Crew/Supervisor gửi review FT của PM | Bị từ chối theo quyền |
| Web cookie thiếu/sai CSRF | Mutation bị từ chối; GET không yêu cầu CSRF |
| Policy/quyền/coverage/evidence bị thay đổi | POST kiểm lại và từ chối phù hợp, không chỉ tin preflight |
| Final FT | PM final-confirmation → Confirmed khi đủ nguồn; không thêm Supervisor final |
| History/correction | Quyết định cũ còn nguyên, currentDecision phản ánh hiệu lực hiện tại |
| Full Signed cũ | Dùng current submission, không reset/reupload nguồn còn hợp lệ; hồ sơ thiếu nguồn vẫn bị chặn |
| Review sau expiry | Chỉ hợp lệ nếu admission START/FINISH ban đầu trong original window và các guard còn đạt |
| Admission ngoài window hoặc mixed execution | Không ép vào policy này |
| UI sau ACCEPT/final | Vẫn hiển thị giờ gốc chưa xác minh, không đánh dấu đạt thời hạn vật lý |

Các ca thu hồi policy/quyền hoặc thay nguồn chỉ thực hiện trong fixture/test được cấp phép. Không tạo lỗi bằng sửa dữ liệu production, sửa clock, TTL hay signature/guard.

## 11. BE đã kiểm đến đâu

Kết quả tập trung trên source cuối được compile trước commit giao:

| Phạm vi | Kết quả | Giới hạn |
| --- | --- | --- |
| API tập trung | 62/62, 0 fail/skip | TestServer với SQL/MinIO cô lập thật; gồm FT/NORMAL, auth/CSRF, replay/concurrency, final/correction, source/Swagger và migration liên quan |
| Unit tập trung | 79/79 | Không phải toàn bộ unit suite |
| SQL Field Discovery/migration chạy riêng | 3/3 | Không phải toàn bộ SQL suite |
| Build/analyzer, format, source evidence, discovery, TRX gate | Đạt; build vẫn có warnings | Không dùng local thay CI đúng SHA |
| Docker HTTP TCP + SQL/MinIO thật | AFTER VERIFIED, strict review 409, policy review 201/replay 200, giữ NOT_VERIFIED | Tool dừng ở Reviewed; final/correction kiểm qua TestServer |
| Android/Web app | Chưa nghiệm thu | Cần Tùng kiểm client thực tế |
| CI commit đã push | Chưa đọc kết quả | Không báo CI PASS |
| Ubuntu production | Chưa kiểm/cập nhật trong task | Không báo API đã sẵn sàng live |

Các lượt test lặp không được cộng thành tổng. Lượt thiếu image/font và timeout tài nguyên đã được tách khỏi kết quả cuối; không giảm assertion, đổi guard hoặc nới gate để lấy xanh.

Riêng policy không thêm migration. **Toàn bộ HEAD tích hợp có migration `20261206200357_CrewFieldDiscovery` từ upstream**, nên phát hành phải rà toàn delta/migration/rollback riêng. Backend phải được phát hành trước FE gửi field mới vì backend cũ có thể từ chối unknown fields. Không dùng health 200 làm bằng chứng contract mới hoặc nghiệp vụ PASS.

Stack proof local cuối trên máy BE: API emulator `10.0.2.2:18205`, storage `10.0.2.2:19205`, chỉ dùng từ emulator cùng host. Bộ `evidence-last-merge` đã được CLI tiêu thụ; không lấy nó làm bộ fresh cho app. Có thể lấy bộ `untouched-mobile` theo manifest mới hoặc AddCases tên mới trong môi trường được phép. Đây không phải host public để máy Tùng truy cập từ xa.

## 12. Khi còn lỗi, gửi lại thông tin nào

Gửi bản đã che secrets:

- Môi trường, API Base URL không có query bí mật, SHA BE đã xác minh nếu biết; app version/commit.
- Vai trò đang dùng, method/path, HTTP status, `ProblemDetails.code`, `correlationId`, thời điểm kèm timezone.
- `projectId/packageId/itemId/taskId`, attempt/submission/review/effect IDs liên quan; phân biệt current submission với originId.
- Readback `executionTime`, `offlineReview`, missingReasons và state trước/sau; `originalTimeVerified`/`executionTimeCompliance` sau review.
- Với replay/version: key định danh và version/ETag liên quan, body request đã bỏ dữ liệu nhạy cảm; không gửi header auth. Nếu log chung cần che cả key.
- Với upload: stage open/PUT/complete/verifier, status/code/correlation, MIME/size/checksum/ETag khi cần. Chỉ gửi hostname/port/path đã loại capability query; không gửi signed URL nguyên bản.

Không gửi password, Bearer token, cookie, OTP, private key, credential file, raw signed package hoặc URL có signature. PM chưa kiểm phiên thực tế thì không kết luận lỗi login/401 đã hết.

## 13. Nguồn đối chiếu cố định

Các link dưới đây được ghim đúng SHA giao, không trỏ HEAD mới hơn:

- [Handoff BE chi tiết và bằng chứng](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/ba42fe735bafbe5e1f97c4c4e815ce1db03873f3/deploy/fe-handoff/FAST-TRACK-OFFLINE-EVIDENCE-ACCEPTANCE.md).
- [DTO review/item](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/ba42fe735bafbe5e1f97c4c4e815ce1db03873f3/RoadGuardSystem.DTOs/Repairs/RepairWorkflowDtos.cs).
- [Policy và original admission window](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/ba42fe735bafbe5e1f97c4c4e815ce1db03873f3/RoadGuardSystem.BusinessObjects/Repairs/FastTrackOfflineReview.cs).
- [Source checker](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/ba42fe735bafbe5e1f97c4c4e815ce1db03873f3/RoadGuardSystem.Repositories/Implementations/Repairs/FastTrackOfflineReviewSource.cs).
- [Immutable decision/readback DTO](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/ba42fe735bafbe5e1f97c4c4e815ce1db03873f3/RoadGuardSystem.BusinessObjects/PersistenceFacts/FastTrackOfflineReviewFacts.cs).
- [OpenAPI snapshot](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/ba42fe735bafbe5e1f97c4c4e815ce1db03873f3/deploy/fe-handoff/openapi.json).
- [Persistent fixture và ownership/cleanup](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/ba42fe735bafbe5e1f97c4c4e815ce1db03873f3/deploy/mobile-signed/README.md).
- [HTTP acceptance, replay, final và correction tests](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/ba42fe735bafbe5e1f97c4c4e815ce1db03873f3/tests/RoadGuardSystem.ApiTests/Offline/ND01OriginalWindowHttpTests.Acceptance.cs).

Tài liệu này có thể gửi nguyên file cho Tùng. Không kèm private state hoặc credential; việc gửi và phát hành server là bước riêng.

## 14. Bổ sung V2 — mixed và FINISH sync muộn

V1 ở các mục trên vẫn giữ request/fingerprint/replay cũ. V2 không tạo route mới: PM tiếp tục POST `/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/attempts/reviews`, với Bearer hoặc cookie + CSRF, Idempotency-Key và strong item If-Match như cũ.

Đọc `executionTime.fastTrack.timeReconciliation` và `executionTime.fastTrack.reconciledReview` trên PM item GET; Crew đọc cùng các field dưới `repairContext` trên task GET. Để gửi V2, cần `reconciledReview.eligible: true`, current effective submission và quyền PM hiện hành.

```json
{
  "fieldSubmissionId": "<current-effective-submission-UUID>",
  "decision": "ACCEPT",
  "reason": "Đã đối chiếu nguồn START, FINISH và ảnh AFTER; chấp nhận kết quả với ngoại lệ thời gian được ghi nhận rõ.",
  "fastTrackOfflineAcceptance": {
    "basis": "FT_RECONCILED_EVIDENCE_REVIEW_V2",
    "evidenceReviewed": true,
    "originalTimeUnverifiedAcknowledged": true,
    "afterEvidenceConfirmed": true,
    "authorizationWindowReviewed": true,
    "timingExceptionAcknowledged": true
  }
}
```

Cần PM chủ động xác nhận **5 mục**, không tự chuyển từ lỗi 409 sang V2. V1 bỏ `timingExceptionAcknowledged`; V2 phải gửi true. 201 commit/200 replay và final-confirmation giữ nguyên. History/currentDecision có basis V2 và snapshot `timeReconciliation`; admission ID của event online có thể null, không giả Guid.Empty.

V2 xử lý được:

- Online START + signed FINISH.
- Signed START + online FINISH trong hạn.
- Full Signed trong hạn.
- START đã được BE tiếp nhận trong hạn, signed FINISH được nhận sau hạn nhưng khai báo hoàn thành trong hạn, có đủ source/evidence/current authority.

Giữ nguyên mốc online. Mốc offline vẫn UNCERTAIN/null; `originalTimeVerified` false và compliance NOT_VERIFIED. PM chấp nhận kết quả với ngoại lệ thời gian, **không xác minh giờ thi công vật lý**.

`timeReconciliation.eventPattern`: `INCOMPLETE/ONLINE/FULL_SIGNED/MIXED`. `status`: `START_SOURCE_REQUIRED`, `FINISH_SOURCE_REQUIRED`, `SOURCE_CONTRADICTORY`, `AUTHORITY_WINDOW_UNPROVEN`, `START_ADMISSION_OUTSIDE_WINDOW`, `DECLARATION_OUTSIDE_WINDOW_OR_ORDER`, `SERVER_EVENTS_IN_WINDOW`, `ADMISSIONS_IN_WINDOW`, `FINISH_RECEIVED_AFTER_WINDOW`. Dùng kèm `suggestedAction` và `reconciledReview.missingReasons`; reconciliation không thay eligibility tổng.

START lần đầu chỉ gửi lên sau khi quyền hết hạn, claimed FINISH quá hạn, nguồn/time metadata mâu thuẫn hoặc thiếu signature/evidence/quyền vẫn bị chặn. Không có nút nhập PM timestamp thành verified. Field Discovery delegated grant vẫn yêu cầu START online. Rejected late START không phải COMMITTED: app giữ package/journal/code và không tự reset clock hoặc xóa hồ sơ.

Mobile thu thập anchor exchange gốc, counter gửi/nhận, elapsedRealtime gồm sleep, event counter và boot continuity theo protocol Time Anchor; ký nguyên timeObservation trong schema2. Không lấy thời điểm nhận replay làm thời điểm nhận exchange gốc, không bịa continuity sau reboot. Metadata này hỗ trợ estimate/contradiction; repo chưa có trusted producer chứng thực giờ vật lý, nên không được báo time attestation PASS.

Retest thêm hai hướng mixed, signed FINISH sync muộn, V2 thiếu/false confirmation, source/quyền thay đổi, retry/concurrent cùng key, final/correction và UI giữ cảnh báo thời gian. Chưa nghiệm thu Android/Ubuntu; kết quả source cuối và SHA giao nằm trong báo cáo bàn giao và handoff V2.

Kiểm BE V2 cuối: **API66/66, unit76/76, SQL22/22, không fail/skip**; build/analyzer, format, source/discovery/affected identities và từng TRX gate đạt. Các lượt chạy trùng không cộng thêm. HTTP TestServer dùng SQL/MinIO thật; chưa chạy Android/Web hoặc persistent TCP proof mới cho V2. Không deploy/SSH/thay stack đang dùng; CI SHA mới chưa xác nhận. File này đã cập nhật V2, các link ba42fe73 ở phần trên vẫn là source V1 ghim lịch sử; xem commit giao mới và handoff V2 cho thay đổi hiện hành.
