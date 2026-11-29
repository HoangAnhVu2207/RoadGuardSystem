# FIELD Web readback và tên actor coverage

Ngày 2026-11-29. Base `dd38465a493823456bb80c1a9b5e1d08c1ed7ffd`. Phạm vi do owner giao trong attachment 9214fe27. `CURRENT_VERIFIED` là BE HTTP/SQL trên fixture cô lập, không phải nghiệm thu UI/runtime. Không migration, không backfill, không đổi guard/lifecycle/signed offline.

## Phần đã có và phần mới

- Đã có trước đợt này: `locationProof`, `currentRepair`, GPS từng ảnh (d800e35); giữ source/hash, proof theo đúng submission/revision. Không chuyển GPS ảnh sang proof.
- Mới: GET Web FIELD trả `taskCode` đã lưu; collection hỗ trợ `status` và `search`; GET road-coverage trả tên account actor theo ID trong mapping, tách khỏi domain fact/hash/receipt.
- Không thay response ghi/replay: taskCode không được chèn vào receipt cũ; sau command FE GET resource để cập nhật mã. POST coverage vẫn trả domain fact, GET mới thêm display.

## FIELD Web/Mobile

Tất cả path dưới `/api/v1`:

| Nguồn | Method/path | Scope |
|---|---|---|
| List Web | GET `/projects/{projectId}/field-inspection-tasks` | PM/Supervisor hiện hành theo project; Crew theo assignment hiện hành |
| Detail Web/API-080 | GET `/projects/{projectId}/field-inspection-tasks/{taskId}` | Guard resource/project/assignment hiện hành |
| List Crew | GET `/me/inspection-tasks` | Crew hiện hành; filter/history/cursor Mobile giữ nguyên |
| Submission/API-096 | GET `/projects/{projectId}/field-inspection-tasks/{taskId}/submissions/{submissionId}` | Đúng project/task/submission và quyền hiện hành |
| Source submission | GET `/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/source-tasks/{taskId}/submissions/{submissionId}` | Guard item/nguồn hiện hành, không mở project nguồn toàn phần |

Web dùng Bearer hoặc Web cookie với `credentials: "include"`; GET không cần CSRF. Không cấp PM/Supervisor quyền gọi collection Crew. `401` thiếu/hết hiệu lực phiên, `403 access_forbidden` hoặc `field_assignment_reassigned` khi guard tương ứng từ chối; `404 not_found` khi resource/scope không khớp theo contract hiện hành. `409 field_submission_snapshot_inconsistent` cho snapshot/persistence mâu thuẫn, không hiển thị dữ liệu suy đoán.

`taskCode` lấy trực tiếp từ `FieldInspectionTask.TaskCode`, không dựng từ taskId. Factory FIELD và repair hiện sinh FIELD-/REPAIR-; đây không phải validation mọi mã lịch sử. Cột SQL bắt buộc, unique, tối đa 80, vẫn có thể chứa chuỗi rỗng legacy: GET trả `""`, FE dùng nhãn “Chưa có mã”; không backfill. Task code Web list/detail và Mobile current cùng taskId phải khớp.

### Query Web

Ví dụ `GET /projects/{projectId}/field-inspection-tasks?status=NewAssigned&search=FIELD-&limit=20`.

- `status`: một tên enum trong bảng dưới, trim, không phân biệt hoa/thường; không nhận số, danh sách dấu phẩy hoặc chuỗi rỗng. Sai trả `400 validation_error`.
- `search`: substring literal của taskCode, trim, không phân biệt hoa/thường; tối đa 80 ký tự sau trim; rỗng/whitespace không lọc. `%` không phải wildcard. SQL parameterized, collation `Latin1_General_100_CI_AS`.
- `limit`: 1–100 (mặc định 50); `afterId`: GUID khác zero lấy từ `nextCursor`. GUID malformed/zero trả 400. Sắp theo SQL Server task Id tăng dần (không sort lại bằng chuỗi GUID trên FE).
- Quyền/project/status/search áp trước pagination SQL. Với dữ liệu không đổi không mất/trùng qua trang. Không có snapshot giữa các request, không có total/count. Không dùng số dòng một trang làm tổng.
- Khi đổi filter hoặc search: xóa afterId, đọc trang đầu. Tra UUID chính xác dùng GET detail, search chỉ tra taskCode. Không dùng cursor Mobile cho Web.
- Index hiện có: TaskCode unique và ProjectId; substring không được hứa index seek. Không thêm index/migration theo giả định.

### Mapping trạng thái

| Web task status | Mobile current status | Ý nghĩa |
|---|---|---|
| Unknown | UNKNOWN | Task chưa phân loại |
| NewAssigned | NEWASSIGNED | Mới giao |
| Accepted | ACCEPTED | Crew đã nhận |
| Rejected | REJECTED | Task hiện tại bị từ chối |
| InProgress | INPROGRESS | FIELD đã bắt đầu (không đồng nghĩa repair execution-start) |
| SupplementRequired | SUPPLEMENTREQUIRED | Đang yêu cầu bổ sung |
| Submitted | SUBMITTED | Đã nộp, chưa hoàn tất review |
| Completed | COMPLETED | FIELD đã hoàn tất theo workflow |
| Cancelled | CANCELLED | Task đã hủy |

Web cần bỏ mapping gom NewAssigned/Accepted hoặc đưa Rejected/Cancelled về Unknown. Không đổi chuỗi BE/Mobile. `assignmentStatus`, `acceptanceOutcome` và task `status` là ba nguồn khác nhau. Lịch sử `?acceptance=REJECTED` có `isHistory:true`, `status:null`, `acceptanceOutcome:"REJECTED"`; sau reassign task hiện hành có thể là NewAssigned. Không lấy rejection cũ ghi đè task mới.

### JSON HTTP thật: list lọc (fixture, không phải ID môi trường dùng chung)

```json
{
  "items": [
    {
      "id": "49a9941d-d317-45be-afec-ccae3b76a3a6",
      "projectId": "5bc6f8c9-0434-4a7e-82f8-8ffb76ecaaf3",
      "defectId": "1311808d-b015-440b-af4d-3e6c6b5e397d",
      "surveyId": null,
      "sourceKind": "REPORTER",
      "routeVersionId": "050486ea-d1c3-41f7-92a7-3a80a74a723d",
      "segmentSetId": "264f7276-df1b-4c09-bf10-3ee09302cbb3",
      "layoutRevisionId": null,
      "slabId": null,
      "purpose": "PreMeasurement",
      "mode": "MEASURE_ONLY",
      "status": "NewAssigned",
      "assignmentId": "30e354b4-daf4-4360-a196-e5f413d6008e",
      "assignedToUserId": "007ce95a-7402-40fd-9782-816c356003d4",
      "version": "AAAAAAAAB/k=",
      "firstStartOriginId": null,
      "latestSubmissionId": null,
      "mapPublicationId": null,
      "crsProfileRevisionId": null,
      "requiredMeasurementType": 4,
      "measurementScope": "{}",
      "instructions": null,
      "dueAt": "2026-11-30T12:29:39.7152149+00:00",
      "repairContext": null,
      "defectTarget": null,
      "taskCode": "FIELD-8f4028090e044a01bc24b99357dcc875"
    }
  ],
  "nextCursor": null
}
```

## Proof: mét, null và zero

Không có proof khai báo: `"locationProof":null`. Có proof nhưng chưa ghi nhận lý trình: response vẫn có `"observedChainageMeters":null`. Giá trị `0` là 0 mét hợp lệ; không dùng truthiness để chuyển thành thiếu. UNKNOWN không trở thành READY chỉ vì hợp lệ cú pháp. Dữ liệu legacy không lưu phân biệt nguồn không được suy lại. Cùng submission/revision đọc trực tiếp và source-task giữ nguyên body và proof; `currentRepair` phản ánh hiện hành, không viết lại submission.

ETag API-080 là task rowversion; API-096: khi không có currentRepair, ETag là ContentHash của submission; khi có currentRepair, ETag là hash của toàn read view nên có thể đổi khi repair hiện hành đổi dù submission/proof bất biến. Đường source-task truyền cùng version của FIELD core. Không dùng task ETag thay thế. `repairContext.itemVersion` thuộc item, không phải task. Không dùng ETag source read thay cho resource write khác. Không đổi signed/canonical payload/hashes.

## Actor coverage: GET-only display

GET `/projects/{projectId}/road-coverage`: PM cần membership PM hiện hành của project; Supervisor active đọc theo quyền global hiện có và project phải tồn tại. Không thêm điều kiện membership cho Supervisor. History giữ toàn bộ field cũ, thêm:

| Field | Semantics |
|---|---|
| actorId | ID lưu trên mapping; không suy từ caller/người phụ trách |
| actorDisplay | Tên account hiện tại, nullable |
| actorDisplaySemantics | CURRENT_ACCOUNT khi resolve account active; không phải tên snapshot lúc xác nhận |
| actorUnavailableReason | null khi resolve tên; DISPLAY_NAME_UNAVAILABLE nếu thiếu tên; ACCOUNT_UNAVAILABLE nếu account không có/không active |

Một batch query theo distinct ActorId, không N+1, không lọc membership hiện tại. Actor đã rời project vẫn hiển thị khi account active. Không thêm email/phone, không gán SYSTEM khi thiếu user, không sửa mapping lịch sử. FK hiện hành hạn chế xóa user đã tham chiếu; ca unavailable chạy bằng account suspended, không phá FK để dựng orphan.

`Cache-Control: no-store`; GET lại để lấy tên mới. `version`/ETag tiếp tục là token concurrency coverage, không hash tên account. Đổi tên không đổi mapping/source/hash/receipt hoặc tạo conflict. POST/replay legacy không được enrich từ tên hiện tại; đọc GET để hiển thị. Không dùng token này như version của directory user.

JSON dưới đây là phần history trích nguyên giá trị từ response HTTP thật (bỏ các field nghiệp vụ cũ cho gọn, không phải response đầy đủ):

```json
{
  "id": "4d6b6f0b-cd0b-4b2f-8a57-09a93f26a714",
  "actorId": "cf6aec70-f6e3-4194-bfc0-c03c35d6d6b0",
  "confirmedAtUtc": "2026-11-29T12:32:16.3645658+00:00",
  "actorDisplay": "Renamed coverage actor",
  "actorDisplaySemantics": "CURRENT_ACCOUNT",
  "actorUnavailableReason": null
}
```

## Retest và bằng chứng

- HTTP test host với SQL Server container cô lập: code/filter/pages, trạng thái, lịch sử reject/reassign, proof null/zero/khác zero, currentRepair/source/direct và guard quyền.
- NORMAL/CONDITIONAL_FT code dùng fixture workflow hiện có. GPS upload dùng MinIO container thật; các ca coverage dùng storage giả lập, không chứng minh storage/deployment production.
- Coverage kiểm current member, member đã rời, suspended; rename không đổi ETag/facts và legacy replay. Legacy mã rỗng được dựng chỉ trên DB fixture, không sửa dữ liệu nghiệm thu.
- OpenAPI từ runtime test: cập nhật ba GET và schema liên quan trong [openapi.json](openapi.json); security không đổi. Không tạo route mới hoặc sửa inventory route count. API manifest dùng exact UTF-8 identities; theory chỉ dùng số 0 và 5.25 để ổn định locale/platform.
- Kết quả cuối và hai lượt self-review nằm trong [spec thực hiện](../../planning/development/FIELD-WEB-READBACK-COVERAGE-ACTORS.md). Các lượt kiểm có trùng không được cộng thành tổng ca duy nhất.
- Chưa kiểm browser/app/F5, chưa full API/SQL lane; chưa build image/cập nhật runtime/server, không push deploy. Source trên nhánh không chứng minh runtime đã nhận bản mới. Knowledge Space chưa đồng bộ: tài khoản hiện không có Space khả dụng; docs repo là bản bàn giao.

FE cần retest cùng taskId qua Web/Mobile, filter rồi đổi trang/đổi filter, rejected history sau reassign, proof null/0, tên actor cũ sau rời membership. Giữ luồng ghi theo header/guard cũ; task này không sửa command.

### Trích readback proof direct/source từ HTTP fixture

Cùng body đã được so sánh hai đường đọc. UUID là của DB test, không dùng gọi runtime.

```json
[
  {
    "id": "713ec876-221d-43a2-be1f-e1d31606fa03",
    "locationProof": null
  },
  {
    "id": "cacc50fd-b005-45fc-9d7e-7ecb3c3b9069",
    "locationProof": {
      "kind": "POSITION_CHECKLIST",
      "checklist": "ROUTE_CHAINAGE_MARKINGS_CONFIRMED",
      "longitude": null,
      "latitude": null,
      "observedSlabId": null,
      "observedSegmentId": null,
      "observedRouteVersionId": "4e4102f8-9371-46d6-8f07-8bd9f78ecc3d",
      "observedChainageMeters": 1
    }
  },
  {
    "id": "f35c9f53-47db-47af-aa1b-9e126572ce8f",
    "locationProof": {
      "kind": "POSITION_CHECKLIST",
      "checklist": "ROUTE_CHAINAGE_MARKINGS_CONFIRMED",
      "longitude": null,
      "latitude": null,
      "observedSlabId": null,
      "observedSegmentId": null,
      "observedRouteVersionId": "4e4102f8-9371-46d6-8f07-8bd9f78ecc3d",
      "observedChainageMeters": 0
    }
  }
]
```

### Kết quả local cuối

47/47 API tập trung; sau sửa boundary status rỗng, 4/4 ca liên quan đạt. 27/27 unit (gồm wire/canonical legacy). Các lượt có trùng, không cộng thành tổng mới. Discovery 247 class và 1.809 identity khớp manifest; TRX gate, build Release/analyzer, format, hai script tài liệu và diff check đạt. GPS/FT dùng SQL/MinIO test cô lập; storage coverage là mock. Chưa chạy full suites hoặc kiểm app/runtime.

Sau push, GitHub CI tự chạy; kết quả CI không được theo dõi/xác nhận trong nhiệm vụ này.

### Sửa mô tả Swagger sau CI 4c1f72c

CI phát hiện operation description quá dài ở SWG-041/042/193. Bản sửa chỉ rút gọn mô tả hiển thị và cập nhật đúng ba chuỗi trong OpenAPI; hướng dẫn chi tiết phía trên và trong instructions giữ nguyên. Không đổi API, field, request/response/schema, filter, status, quyền, ETag hoặc lifecycle; FE không cần nối thêm field/API. Kết quả 47 ca trước đó chạy trước phần mô tả cuối, không phải bằng chứng test concise-description đã đạt trên commit 4c1f72c. Kết quả kiểm lại toàn class Swagger trên bản sửa được ghi trong spec thực hiện.

Kiểm lại bản sửa CI: toàn class ManualSwaggerContractTests **40 PASS / 0 FAIL / 0 SKIP**, gồm test giới hạn mô tả, ETag triage và source-evidence/contract. Ba mô tả còn 179/220/177 ký tự và khớp snapshot runtime. Toàn bộ 238 operation thuộc gate đạt giới hạn 320; 989 parameter description đạt giới hạn 250. Có 18 mô tả ngoài catalog Manual đã dài từ base, không thay đổi và không thuộc bản sửa FIELD này. Build Release/analyzer, TRX gate, kiểm tài liệu/JSON và diff check đạt. Không chạy SQL/MinIO hoặc full suite cho thay đổi mô tả. FE không cần tích hợp bổ sung.
