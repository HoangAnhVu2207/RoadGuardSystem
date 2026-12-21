# RoadGuard R2 · Mobile | Crew, lô đo và đồng bộ ngoại tuyến

**Mục tiêu.** Giữ màn Nhiệm vụ, chi tiết lô, biểu mẫu đo, chụp ảnh, sửa chữa và hàng đợi cũ. Thêm xử lý theo từng điểm và giao thức V4 có chọn lọc. Tài liệu tập trung vào Crew, không thay luồng Reporter hoặc Operator.

> **Phạm vi** · BE R2 local ngày 21/12/2026, phát triển từ `9213841e3821d0925b672c15036d80df8147f41c`. SHA này là nền trước R2. Chưa có SHA phát hành, chưa push hoặc cập nhật Ubuntu. Cờ `Features:FieldPointPolicyAuthorityEnabled` mặc định tắt. Tài liệu mô tả BE và đề xuất tích hợp giao diện, chưa xác nhận ứng dụng đã làm.
>
> **Cách dùng** · Giữ màn, client HTTP, đăng nhập, upload, phân quyền và luồng cũ. Chỉ mở tính năng mới khi môi trường đã có migration, API và cờ tương ứng. Nhóm/lô còn phụ thuộc `Features:DefectGroupsEnabled`. Không gửi thử lệnh ghi để dò cờ. Không tự gửi lại theo luồng cũ nếu lệnh R2 lỗi.

## 1. Đọc đúng phiên bản trước khi bật nút

| Dữ liệu nhận được | Cách xử lý |
|---|---|
| Task cũ thiếu hai trường mới | Giữ luồng cũ. Không tự gắn policy vừa được phát hành |
| `measurementExecutionMode=MEASURE_ONLY` | Chỉ đo, không START sửa theo policy. Có thể gửi hồ sơ đo đủ để PM xét |
| `measurementExecutionMode=POLICY_CONDITIONAL_REPAIR` | Có `policySetRevisionId` đã chốt. Kiểm từng điểm. Việc nhận task chưa cấp quyền sửa |
| Point cũ flow 2 | Giữ route, source, grant, lịch sử và giao thức cũ |
| `flowVersion=3`, `authorityMode=PROJECT_POLICY` | Đọc `assignmentMode` trên point. Không yêu cầu PM tạo `point-execution-grants` cho bản này |
| `subjectKind=ASSIGNED_DEFECT` | Dùng Defect thật đã giao. Không tạo nguồn phát sinh, không gửi lại quyết định nguồn |
| `subjectKind=DISCOVERED_SOURCE` | Điểm mới B có nguồn riêng. Có thể chưa có `defectId`. Không lấy ID lỗi A gán cho B |
| Offline `schemaVersion=4` | Chỉ cho point mới khi chuẩn bị snapshot tương ứng. Không sửa hàng đợi V1/V2/V3 |

**Ví dụ xuyên suốt.** PM giao hai lỗi A và C. A đo đủ và đạt điều kiện, Crew có thể sửa ngay khi BE nhận START của A. C vượt ngưỡng thì nộp hồ sơ đo để chuyển NORMAL. Nếu đang sửa NORMAL A mà thấy B, Crew tạo điểm phát sinh B. Không đổi A thành FastTrack, không lấy ảnh A cho B. Việc B được xác nhận không tự đóng A hay cả lô.

### Quy ước đường dẫn và phiên bản

- `P=/api/v1/projects/{projectId}`, `T=P/field-inspection-tasks/{taskId}`, `B=P/field-repair-points/{pointId}`, `I=P/repair-packages/{packageId}/items/{itemId}`. Thay tên viết tắt trước khi gọi. Toàn bộ ID gọi API là UUID đầy đủ.
- Ví dụ dùng chuỗi `<…>` làm chỗ điền. Dùng UUID, thời gian ISO 8601 UTC, enum và dữ liệu thực từ môi trường. Không gửi tên viết tắt, chuỗi mẫu hay field UI thừa. Body nhiều lệnh từ chối thuộc tính ngoài hợp đồng.
- Lệnh ghi dùng `Idempotency-Key` ổn định cho một ý định. Nếu DTO có `originId`, tạo một lần và giữ lại. Khi mất phản hồi, gửi lại đúng key, body, phiên bản và origin ban đầu. Khi người dùng đổi nội dung, đọc lại tài nguyên trước khi lập lệnh mới. Chặn double tap.
- `If-Match` dùng ETag mạnh, ví dụ `"AbCd=="`. Giữ dấu nháy một lần. Nếu chỉ có version gốc trong JSON thì bọc một lần khi đặt header. Trong JSON gửi version gốc. Không dùng ETag storage làm phiên bản task/point.
- GET T lấy version task. GET B lấy version point. `sourceVersion` cho lệnh nguồn. `subjectVersion={kind,id,version}` là phiên bản Defect hoặc observation. `normalReferral.version` là phiên bản hồ sơ đo để tái sử dụng. Không hoán đổi.
- Lệnh tạo thành công thường trả 201, replay có thể trả 200. Đọc dữ liệu thật sau lệnh. Với point, phân biệt response record trực tiếp và response lệnh có `entryId`, `point`. Khi thiếu trường bắt buộc, GET lại thay vì dựng version giả.

### Đọc danh sách và chi tiết

`GET P/field-repair-points?flowVersion=3&limit=50`. Có thể thêm `parentTaskId` hoặc `state`. Trang trả `items, nextCursor, limit`. Gửi `nextCursor` đã URL-encode vào `cursor`, giữ nguyên actor, role, project, task, state và limit 1–100. Đổi bộ lọc thì bỏ cursor. Không truyền flowVersion cho danh sách legacy. Không trộn cache hai luồng.

`GET B` trả thông tin điểm. `GET B/history?afterEntryId={entryId}` dành cho PM/Crew có quyền, lần đầu bỏ tham số. Dùng `nextAfterEntryId`, không dùng cursor danh sách. Lịch sử có `entries[].kind, actorId, originId, serverRecordedAt, contentHash, payload`. Thứ tự phân trang theo ID, muốn dựng dòng thời gian thì dùng mốc server. Không đưa payload riêng tư vào log.

| Nhóm trường GET B | Dùng để làm gì |
|---|---|
| `id, projectId, parentTaskId, assignmentId, crewId` | Kiểm đúng ngữ cảnh, tách điểm con trong cùng task |
| `subjectKind, sourceState, sourceVersion, subjectVersion, defectId` | Phân biệt nguồn với trạng thái thi công. Nguồn phát sinh có thể chưa được nhận |
| `state, version, latestAssessmentId, latestSubmissionId, latestReviewId` | Chọn thao tác và phiên bản. Không suy đã final từ review |
| `measurement.facts, measurement.photos, measurement.contentHash` | Hiện số đo, vị trí, phạm vi, bằng chứng gốc khi đã có assessment |
| `evaluation.measurementReadiness, fastTrackDisposition, rules, reasonCodes, executionAdmission` | Đo đủ hay chưa, có hợp ngưỡng không, BE đã ghi START chưa |
| `parentStartOriginId, originalStartedAt, windowExpiresAt, startOriginId, finishOriginId` | Cửa sổ gốc và quan hệ giữa các lần thực thi |
| `startedAt, finishedAt, claimedStartedAt, claimedFinishedAt, executionTimeBasis` | Tách mốc BE nhận và mốc thiết bị khai. Trường chưa phát sinh có thể null |
| `normalReferral.id, measuredSubmissionId, assessmentId, state, version, contentHash, measurementAccepted` | Xét đo và chuyển vào NORMAL. Chỉ dùng khi đúng assessment hiện tại |


## 2. Từ danh sách nhiệm vụ đến điểm cần đo

| Vị trí trên app | Phần cần bổ sung |
|---|---|
| Danh sách nhiệm vụ | Nhãn “Chỉ đo”, “Được xét sửa theo chính sách” hoặc luồng cũ. Mã rút gọn chỉ để hiển thị |
| Chi tiết lô | `GET P/measurement-batches` và `GET P/measurement-batches/{batchId}`. Mỗi `items[].fieldTaskId` mở task riêng. Hiện parentBatchId nếu là lô bổ sung. Không lấy batchId làm taskId |
| Chi tiết task | Tải lại assignment hiện hành, mode, set, deadline, task version, route và segment. Bật thao tác theo role và trạng thái thực tế |
| Danh sách điểm | `GET P/field-repair-points?flowVersion=3&parentTaskId={taskId}&limit=50`. Không coi trang đầu rỗng sau khi lọc là toàn bộ. Tách A đã giao và B/C phát sinh |
| Đo tại điểm | Hiện lần đo hiện tại, vị trí, ảnh, điều kiện dừng, quyền sửa. Cho xem lý do khi bị chặn |
| Sửa chữa | Tách START task cha, START điểm và FINISH điểm. Sau khi nộp hiện trạng thái PM phản hồi |
| Đồng bộ | Hiện từng thao tác đang lưu máy, chờ ảnh, đã nhận bền vững hoặc cần xử lý. Không ghi “PM đã duyệt” chỉ vì sync 200 |

### 2.1. Nhận việc và bắt đầu task cha

1. GET T. Nếu chưa nhận, `POST T/accept` với key, If-Match task, body `{"reason":"<lý do nhận>"}`. Không nhận lại task đã nhận.
2. Đọc lại task khi cần lấy phiên bản mới. `POST T/start` theo luồng cũ với `{"originId":"<uuid>","claimedAt":"<utc>"}` và If-Match task. Lưu lần START gốc mà BE đã nhận, không tạo lại khi đổi mạng.
3. Đọc đúng `assignmentId` đang hiệu lực. Khi đổi Crew, không dùng assignment cũ để tiếp tục lệnh mới. Với set đã biết, `GET P/field-policy-sets/{setId}` trong quyền assignment. Đây là dữ liệu để hiển thị, không phải grant.
4. Hạn tối đa là 24 giờ từ START gốc đã xác minh của task cha, có thể ngắn hơn bởi dueAt, policy, snapshot và quyền native. Đọc `windowExpiresAt` khi có. Tới đúng mốc hết hạn thì không còn quyền START. Không lấy giờ mở app, phát hiện B hay sync làm mốc mới.

### 2.2. Ghi nhận điểm

`POST T/repair-points` dùng key và ETag của T. Tạo UUID một lần, lưu cùng bản nháp trước khi gửi.

```json
{
  "clientObservationId":"<uuid-điểm>",
  "assignmentId":"<assignment-hiện-hành>",
  "flowVersion":3,
  "subjectKind":"ASSIGNED_DEFECT"
}
```

- Điểm A đã giao có một bản ghi theo task, assignment và Defect. Sau reload tra danh sách trước khi tạo. Nếu `assigned_point_already_recorded`, tìm bản đã có. Không sinh Defect mới hoặc gắn grant tay.
- Khi phát hiện B chọn `DISCOVERED_SOURCE` với UUID mới. Mỗi lỗi có point, ảnh và hồ sơ riêng. Nếu task cha là NORMAL, chỉ được tạo B/C phát sinh. Chuyển A sang FastTrack sẽ bị `point_parent_mode_not_supported`.
- Với NORMAL không có intent, BE chọn set dự án ở thời điểm record nếu chỉ một set hiệu lực. Không có set thì chỉ đo. Nhiều set thì dừng và báo PM xử lý. Không chọn set dễ đạt hơn.
- Thành công lưu `id` từ kết quả, GET B và dùng ETag mới của B. Nếu `sourceState=DRAFT` thì nguồn chưa tới PM. Không suy quyền sửa từ việc tạo thành công.

## 3. Ảnh online, từ chụp đến VERIFIED

| Loại ảnh trong point | purpose khi POST /api/v1/uploads online | Số lượng |
|---|---|---|
| BEFORE | FIELD_OBSERVATION_BEFORE | 3–5 |
| MEASUREMENT | FIELD_POINT_MEASUREMENT | 3–5 |
| AFTER | FIELD_POINT_AFTER | 3–5 khi nộp kết quả |

**Online lấy targetId là pointId.** Tách client gọi API có Bearer khỏi client PUT storage. Dùng ảnh JPEG/PNG gốc đã chốt, một captureOriginId ổn định mỗi ảnh. Nếu xử lý kích thước thì thực hiện trước lúc tính checksum và ký. Không thay bytes sau khi đã chốt.

1. `POST /api/v1/uploads` với key. Ví dụ ảnh đo:

```json
{"projectId":"<project>","targetId":"<point>","purpose":"FIELD_POINT_MEASUREMENT","fileName":"do.jpg","mediaType":"image/jpeg","sizeBytes":123456,"checksumSha256":"<sha256-hex-của-file>"}
```

2. Lưu `id` của upload và `fileId` riêng. `POST /api/v1/uploads/{uploadId}/part-urls` với `{"partNumbers":[1]}` cho ví dụ một phần. Nhiều phần tuân theo kích thước và hợp đồng uploader hiện có.
3. PUT đúng bytes lên `parts[].url` nguyên gốc, giữ host, port, path, query và header đã ký. Không đính Bearer/cookie/CSRF. Lấy ETag của **từng part** kể cả dấu nháy theo response. Nếu URL hết hạn, xin URL mới cho session đủ điều kiện. Không tự thay hostname.
4. `GET /api/v1/uploads/{uploadId}` lấy ETag session. `POST /api/v1/uploads/{uploadId}/complete` dùng If-Match session và key, body `{"checksumSha256":"<hash>","parts":[{"partNumber":1,"eTag":"<ETag-storage>"}]}`. Không dùng ETag session thay eTag của part.
5. 202 nghĩa là chờ kiểm. Đọc lại upload bằng cơ chế retry có giới hạn của app. Chỉ khi `status=VERIFIED` mới dùng `version` mới nhất làm fileVersion. Chưa đạt thì giữ bản nháp. App không gọi worker xác minh nội bộ.
6. Tạo mỗi phần tử `photos[]` theo dạng sau. Trong mảng này dùng tên ngắn, không dùng purpose lúc tạo upload.

```json
{"fileId":"<file-id>","captureOriginId":"<uuid-lần-chụp>","purpose":"MEASUREMENT","checksumSha256":"<sha256-hex>","fileVersion":"<version-sau-verified>","capturedAt":"<utc>","captureFacts":{}}
```

Không lặp fileId, captureOriginId hoặc checksum trong bộ ảnh. Không tráo ảnh giữa hai điểm. Giữ nguyên bộ BEFORE và MEASUREMENT sau START. Với point mới, chụp và lưu AFTER theo quy trình thực tế, tải ảnh AFTER online khi FINISHED hoặc SUPPLEMENT_REQUIRED. Khi gặp sự cố giữa chừng không tạo FINISH giả để mở upload.

## 4. Nguồn mới và đánh giá số đo

### 4.1. Chỉ khi phát sinh B/C

`POST B/source-submissions` dùng key và If-Match từ `sourceVersion` của B. Gửi `originId, grantId:null, description, defectTypeCode, severity, observedAt, locationProof, scope, measurements, stopConditions, evidence, checklistVersion`. Dùng dữ liệu quan sát thực. `evidence` lấy từ ảnh BEFORE đã VERIFIED tại B, mỗi phần tử dạng sau.

```json
{"fileId":"<file>","checksumSha256":"<sha256>","longitude":null,"latitude":null,"capturedAt":"<utc>"}
```

GET lại B để nhận sourceState, subjectVersion và ETag point. `PENDING_PM` cho biết đã gửi nguồn. PM xét nguồn độc lập với xét kết quả. Không đợi PM cấp grant thủ công. Nếu nguồn bị trả bổ sung thì sửa đúng nguồn được yêu cầu. Với ASSIGNED_DEFECT bỏ toàn bộ bước này.

### 4.2. Đánh giá cả A và B

`POST B/assessments` với key và If-Match point. Ví dụ rút gọn bên dưới trình bày hình dạng dữ liệu. **Trước khi gửi phải thay photos rỗng bằng 3–5 ảnh BEFORE và 3–5 ảnh MEASUREMENT ở mục 3.** Chỉ V4 mới tách ảnh khỏi body. Giá trị số, checklist và loại đo trong ví dụ không phải ngưỡng chung.

```json
{
  "originId":"<uuid-assess>",
  "source":null,
  "photos":[],
  "policyFacts":{
    "defectTypeCode":"<mã-loại-lỗi>",
    "severity":1,
    "observedAt":"<utc>",
    "locationProof":{
      "kind":"POSITION_CHECKLIST","checklist":"SEGMENT_MARKINGS_CONFIRMED",
      "longitude":null,"latitude":null,"observedSlabId":null,
      "observedSegmentId":"<segment>","observedRouteVersionId":"<route-version>",
      "observedChainageMeters":112
    },
    "scope":{
      "physicalRoadId":"<road>","routeVersionId":"<route-version>",
      "segmentSetId":"<segment-set>","layoutRevisionId":null,"slabId":null,
      "fromMeters":110,"toMeters":115,"offsetFromMeters":0.5,"offsetToMeters":1.5
    },
    "measurements":[{
      "sampleId":"depth","type":"DepressionDepth","value":1,"state":"KNOWN",
      "unknownReason":null,"dimension":"LENGTH","unit":"mm",
      "longitude":null,"latitude":null,"locationReason":"Đo theo lý trình",
      "instrument":"Thước đo sâu","method":"Đo trực tiếp","notes":"FIELD"
    }],
    "stopConditions":{"DANGER":false},
    "checklistVersion":"<phiên-bản-checklist>"
  }
}
```

- Không gửi source legacy cùng policyFacts. `scope` ở đây là object. `measurementScope` trong task là chuỗi JSON. Segment quan sát nằm ở locationProof, không tự thêm segmentId vào RepairActualScopeData.
- `severity` theo enum BE 0 Unknown, 1 Low, 2 Medium, 3 High, 4 Critical. Không dùng giá trị mặc định để thay thao tác quan sát. Chỉ cho xác nhận vị trí khi Crew thực sự đối chiếu đúng tuyến, segment và lý trình nằm trong khoảng đo. GPS ảnh Drone dùng tham khảo, không tự xác nhận checklist. GPS_CAPTURE đơn lẻ không thay được kiểm vị trí này.
- Sinh trường đo theo policy/schema thực tế. Giữ đơn vị, số thập phân và chiều đo. Không làm tròn để lọt ngưỡng. Không biến UNKNOWN thành số 0 hay điền false hàng loạt cho điều kiện dừng. Ngưỡng biên bao gồm min và max.
- Đọc `entryId` của assessment và đối chiếu `point.latestAssessmentId`. Giữ `point.subjectVersion` đúng lần đánh giá. Nếu nguồn, policy hoặc assignment thay đổi, GET lại và xử lý yêu cầu đánh giá mới.

### 4.3. Quyết định nút sau đánh giá

| Giá trị BE | Cách hiển thị |
|---|---|
| NEEDS_SUPPLEMENT | Hiện phần thiếu, quay lại số đo/vị trí/ảnh. Không tự chuyển NORMAL |
| CONFIGURATION_BLOCKED | Hiện lý do thiếu hoặc mơ hồ cấu hình, báo PM |
| READY + NORMAL_CANDIDATE | Cho nộp đo trước START khi nguồn và phiên bản phù hợp |
| READY + ELIGIBLE | Có thể đề nghị START nếu mode conditional và không còn lý do chặn. BE kiểm lại khi bấm. Trước START cũng có thể nộp đo nếu chọn xử lý NORMAL |
| BLOCKED hoặc có reasonCodes chặn thi công | Không báo được phép sửa. Hiện nguyên nhân cụ thể. Xét riêng điều kiện nộp đo, không suy từ lỗi START |
| NOT_GRANTED_UNTIL_START / COMMITTED | Chưa cấp quyền / START đã được BE ghi nhận. Không dùng trạng thái thứ hai để suy điểm đã hoàn thành |

## 5. Thực hiện từng điểm

### 5.1. Đủ điều kiện sửa

Mỗi POST dùng key và ETag point hiện tại. Sau từng lệnh lưu kết quả và cập nhật GET B khi cần. Không dùng originId do client tạo thay mọi loại ID.

| Thao tác | Body và điều kiện |
|---|---|
| `POST B/starts` | `{"originId":"<uuid-start>","dependencyId":"<latestAssessmentId>"}`. Chỉ sau ASSESSED. BE kiểm quyền, membership, phạm vi, thời gian, policy, nguồn, coverage, xung đột và ảnh. Thành công IN_PROGRESS |
| `POST B/finishes` | `{"originId":"<uuid-finish>","dependencyId":"<startOriginId>"}`. Dùng startOriginId từ point, không dùng ID assessment hay START task cha. Thành công FINISHED |
| `POST B/submissions` | `originId, assessmentId, startOriginId, finishOriginId, photos`. Online ghép nguyên hai bộ ảnh đánh giá với AFTER mới. Thành công PENDING_REVIEW |
| PM yêu cầu bổ sung | SUPPLEMENT_REQUIRED. Nộp lại đúng point và các mốc gốc, chỉ bổ sung phần được phép. Không sửa bộ ảnh trước START |
| PM đã ACCEPT | PENDING_REVIEW có latestReviewId. Hiện “Chờ PM xác nhận cuối”. Chỉ CONFIRMED mới hoàn tất điểm |
| `POST B/incidents` | `originId, startOriginId, reason, photos`. Lý do thực tế tối đa 1.000 ký tự. Mảng ảnh 0–5 AFTER hợp lệ. Không gửi null. Khi chưa có ảnh hợp lệ, báo sự cố với mảng rỗng |
| INCIDENT_REVIEW | Dừng thao tác bình thường, chờ PM. NORMAL_REQUIRED hoặc SOURCE_REJECTED là quyết định xử lý sự cố, không phải hồ sơ đo trước START |

Không suy đã xong task cha, Case hay Defect từ kết quả một điểm. Khi `field_point_work_pending`, mở danh sách điểm liên quan cho Crew xử lý.

### 5.2. Chỉ đo hoặc vượt ngưỡng

Trước khi START, `POST B/normal-referrals` dùng key và If-Match point. Ví dụ:

```json
{
  "originId":"<uuid-referral>","assessmentId":"<latestAssessmentId>",
  "subjectVersion":{"kind":"ASSIGNED_DEFECT","id":"<defect>","version":"<raw-version>"}
}
```

Lấy nguyên subjectVersion của kết quả hiện hành, với B là DISCOVERED_SOURCE. Khi state=NORMAL_REFERRED, xem thêm normalReferral.state. PENDING_REVIEW hoặc ACCEPTED khóa assessment, không ghi đè. SUPPLEMENT_REQUIRED hoặc REJECTED cho phép đánh giá lại khi còn quyền, lập hồ sơ mới theo assessment mới. Không gửi cùng measurement thêm lần nữa. PM nhận số đo không đồng nghĩa Crew đã được giao sửa NORMAL. Không tạo ảnh AFTER, FINISH hoặc FIELD CONFIRM giả.

### 5.3. Crew nhận nhiệm vụ NORMAL mới

Nhận task mới, ACCEPT và START theo NORMAL cũ. Khi có tham chiếu đo được duyệt và được cấp quyền, dùng `POST I/tasks/{taskId}/assessment` với key và **ETag item**. Đây là assessment của NORMAL, khác `B/assessments`.

```json
{
  "originId":"<uuid>","fieldFirstStartId":"<start-của-task-NORMAL>",
  "measurements":null,"evidence":null,"locationProof":null,
  "measuredSource":{"kind":"POINT_MEASUREMENT","id":"<referral-id>","version":"<referral-version>","contentHash":"<hash-assessment>"}
}
```

Chỉ hiện “Dùng lại số đo đã duyệt” khi có đủ id, version, hash từ nguồn được phép đọc và gắn đúng item. Người làm NORMAL có thể khác người đo. Không giả định Crew mới đọc được point cũ. Test BE đã kiểm đường ghi với tham chiếu hợp lệ, chưa xác nhận mọi GET task trả đủ tham chiếu cho Crew mới. Nếu thiếu, ghi rõ response thiếu cho BE, không tự ghép bằng defectId hoặc dùng phiên PM. Giữ đường đo mới hiện có khi cần, không trộn hai bộ dữ liệu. Kiểm readiness sau lệnh. AFTER phải chụp mới và giữ quy trình NORMAL đến SUP final.

## 6. Offline V4 · tích hợp vào hàng đợi cũ

### 6.1. Chuẩn bị khi có mạng

1. Dùng đăng ký thiết bị hiện có. Phân biệt sourceDeviceId của thiết bị với deviceRegistrationId được BE cấp. Không xuất private key, không đổi cách quản lý khóa hay định dạng gói cũ.
2. `POST P/offline/snapshots` với `{"deviceRegistrationId":"<registration>","taskId":"<task>","prepareFieldPolicyPoints":true}`. Không bật cùng prepareFieldPoints hay prepareFastTrackOffline. Đọc lại `GET P/offline/snapshots/{snapshotId}` khi cần.
3. Tìm `fieldPolicyPointAuthority` trong dữ liệu snapshot. Kiểm schemaVersion 4, snapshotId, projectId, taskId, assignmentId, actorId, deviceRegistrationId, issuedAt. Lưu nguyên snapshot và taskVersion. Không dùng snapshot của user hoặc task khác.
4. Đọc `assignmentMode, policySetRevisionId, policySet, policies[], measurementScope, requiredMeasurementType`. Mỗi policy có id, defectTypeCode, checklistVersion, publishedAt, revoked, measurements, stopConditions. Đọc `points[]` với id, version, state, subjectVersion, startOriginId và finishOriginId.
5. Kiểm `parentStartOriginId, originalWindowStartedAt, windowExpiresAt, reasonCode`. Khi không có cửa sổ hợp lệ, không mở quyền START offline. Vẫn lưu đo/báo theo khả năng thật. Tải snapshot mới không gia hạn quyền. Không hiển thị `executionPermission=REQUIRES_PINNED_POLICY_AND_ORIGINAL_WINDOW` như giấy phép vô điều kiện.
6. Ghi rõ trên UI “Thời gian thiết bị khai, chờ BE đối chiếu”. START offline lần đầu tới BE sau khi quyền hết hạn vẫn bị từ chối. Nếu chuẩn bị rời mạng dài, đồng bộ START sớm khi có thể. Không hứa đồng bộ muộn chắc chắn được chấp nhận.

### 6.2. Một thao tác đã ký

Giữ cơ chế ký manifest hiện có. Với V4 dùng `POST P/offline/sync`. Ví dụ cấu trúc một record mới, chưa có chữ ký thật:

```json
{
  "batchId":"<batch-đồng-bộ>",
  "sourceDeviceRegistrationId":"<registration>",
  "operations":[{
    "schemaVersion":4,"originId":"<point>","effectId":"<point>",
    "kind":"POINT_RECORD","originalActorId":"<crew>",
    "sourceDeviceId":"<device>","snapshotId":"<snapshot>",
    "taskId":"<task>","assignmentId":"<assignment>","taskVersion":"<snapshot.taskVersion>",
    "corePayloadHash":"<hash-v4>","dependencies":[],"claimedFinishedAt":null,
    "point":{
      "pointId":"<point>","action":"record",
      "body":{"clientObservationId":"<point>","assignmentId":"<assignment>","flowVersion":3,"subjectKind":"ASSIGNED_DEFECT"},
      "captures":[]
    }
  }],
  "signature":"<ký-bởi-thiết-bị>"
}
```

- batchId đồng bộ không phải ID lô đo. Trong luồng BE đã kiểm, effectId bằng originId của từng operation. Riêng record, pointId = clientObservationId = originId. Các thao tác khác có originId riêng, body.originId khớp envelope.
- V4 băm SHA-256 trên UTF-8 JSON của object theo thứ tự `schemaVersion, taskId, assignmentId, originalActorId, point`, xuất hex thường. Đối chiếu `OfflineFieldPolicyPointProtocol.CoreHash` với System.Text.Json Web defaults, gồm cách serialize thời gian, null, số và ký tự escape. Không đưa toàn bộ batch vào core hash. Giữ ký manifest, descriptor, envelope hash và xác thực thiết bị riêng như giao thức cũ. So sánh payload thật với fixture trước phát hành, không mặc định JSON.stringify tương đương byte.
- `point` gồm pointId, action, body, captures và occurredAt khi có. Body là object, tối đa 131072 ký tự raw. Không nhận trường trùng kể cả khác hoa thường. Không sửa body sau ký. Không gửi occurredAt ngoài start/finish. Với hai action này dùng UTC offset 0, giữ thời điểm khai thật.
- Khi gửi chuỗi trong cùng batch, giữ thứ tự phụ thuộc và `dependencies` là originId thao tác trước liên quan. Với từng bước đã nhận, lấy snapshot phù hợp và các ID đã được xác nhận. Không thay dependencyId trong body bằng số thứ tự hàng đợi.

| action | kind | Body và capture |
|---|---|---|
| record | POINT_RECORD | Như ví dụ, không capture |
| source | POINT_SOURCE | Chỉ B/C, grantId null, evidence rỗng, khai BEFORE trong captures, tối đa 5 |
| assess | POINT_ASSESSMENT | source null, policyFacts thật, photos rỗng. Đưa 3–5 BEFORE và 3–5 MEASUREMENT vào captures |
| start | POINT_START | originId, dependencyId của assessment. Không capture, có occurredAt |
| finish | POINT_FINISH | originId, dependencyId bằng startOriginId. Không capture, có occurredAt |
| submit | POINT_SUBMISSION | originId, assessmentId, startOriginId, finishOriginId, photos rỗng. Chỉ khai 3–5 AFTER mới. BE lấy ảnh đo đã chốt |
| incident | POINT_INCIDENT | originId, startOriginId, reason, photos rỗng. Tối đa 5 AFTER |
| normal-referral | POINT_NORMAL_REFERRAL | originId, assessmentId, subjectVersion. Không capture, trước START |

Trong V4, nếu chưa lấy được version nguồn lúc lập chuỗi đo, chỉ dùng `subjectVersion.version="ASSESSMENT_SUBJECT"` khi kind/id khớp chính xác nguồn của assessment và dependencies chứa origin của assessment đã được áp dụng trước. Online luôn gửi version thật. Không tự đổi gói V3 thành V4.

### 6.3. Ảnh đã ký và retry

Mỗi capture giữ bytes gốc, metadata và liên kết điểm. Một khai báo ví dụ:

```json
{"captureOriginId":"<uuid-capture>","purpose":"BEFORE","checksumSha256":"<64-hex>","mediaType":"image/jpeg","sizeBytes":123456,"capturedAt":"<utc>"}
```

Nếu có facts thì phải là object tối đa 8192 ký tự raw. Tối đa 10 capture mỗi operation, tuân giới hạn từng action. Không trùng ID/hash. Không đổi captureOriginId dù người tải là chính Crew.

1. Gửi batch đã ký. HTTP 200 chưa đủ. Đọc từng `items[]`, code, state, durableAcknowledgment và admission. Chưa có ACK thì chưa xóa gói và ảnh.
2. Khi `admission.captures[].uploadStatus=NOT_CREATED` và chưa có fileId, tìm đúng bytes theo captureOriginId. `POST /api/v1/offline/uploads`. **Target là taskId, purpose là tên ngắn trong khai báo**.

```json
{
  "admissionId":"<item.admission.id>","captureOriginId":"<uuid-capture>",
  "upload":{"projectId":"<project>","targetId":"<task>","purpose":"BEFORE",
    "fileName":"signed-point.jpg","mediaType":"image/jpeg","sizeBytes":123456,
    "checksumSha256":"<đúng-hash-đã-ký>"}
}
```

3. Dùng part-urls → PUT → ETag → complete → VERIFIED theo mục 3. Khi đã có fileId, tiếp tục session đang có thay vì tải trùng. Sau xác minh gửi lại đúng gói đã ký. Nếu gói nhiều bước, có thể cần vài vòng admission và upload.
4. Chỉ ghi đã đồng bộ cho từng item có `durableAcknowledgment=true`. Nếu rớt mạng sau commit, tra `GET P/offline/batches/{batchId}` hoặc `GET P/offline/origins/{originId}` rồi replay gói gốc khi cần. Không gửi online song song cùng origin. Lưu mapping origin → effect → point → file và receipt trước khi dọn theo chính sách lưu trữ cũ.
5. Retry có giới hạn cho lỗi mạng. Khi bị từ chối do version, reassignment, thiếu quyền hoặc hết hạn, giữ gói gốc và đưa vào “Cần xử lý”. Không tự ký lại với snapshot mới để né lỗi. Nếu `point_snapshot_policy_changed`, tải lại task và policy để xem xét thao tác tiếp theo.

### 6.4. Bàn giao và thời gian

- Giữ luồng package bảo vệ bằng khóa người nhận. Test dùng `POST P/offline/packages/export`, người có quyền cấp `POST P/offline/grants`, người nhận `POST P/offline/import`. Giữ `pointResourceId` trong mô tả phạm vi từng operation cùng các hash, task, assignment và snapshot. Grant bàn giao khác với grant sửa thủ công.
- Original actor và thiết bị ký vẫn là Crew. Người nhận ký endorsement theo protocol cũ, có thể là người tải ảnh thực tế. Không thay uploader hoặc original actor bằng user đang mở app.
- Không trộn online và offline cho cặp START/FINISH. Cùng thiết bị ký, đúng origin và có receipt cả hai. Giờ kết thúc khai không trước giờ bắt đầu, không ở tương lai, phải trước hạn. Nếu FINISH khai hợp lệ nhưng đến server muộn, PM phải xét ngoại lệ rõ ràng. Không đổi giờ. Trạng thái OFFLINE_UNCERTAIN vẫn giữ sau duyệt.
- Nguồn triển khai `RoadGuardSystem.BusinessObjects/Offline/OfflineFieldPolicyPointProtocol.cs`, `OfflineFieldPointProtocol.cs`, `RoadGuardSystem.DTOs/Offline/OfflineWorkflowDtos.cs`, `RoadGuardSystem.Services/Implementations/Offline/OfflineWorkflowEngine.cs` và `tests/RoadGuardSystem.ApiTests/Inspections/FieldPolicyPointHttpTests.Offline.cs`.

## 7. Checklist nghiệm thu trên thiết bị

| Ca kiểm | Điều kiện đạt |
|---|---|
| Nâng phiên bản khi còn queue cũ | V1/V2/V3 đọc và gửi nguyên bản, không đổi hash hoặc mất file |
| Task chỉ đo, sau đó PM phát hành policy | Không tự hiện quyền sửa |
| Lô A và C | START A không cần C hoàn tất. Lô bổ sung không tạo A lần hai |
| Đang làm NORMAL A gặp B | B có nguồn, ảnh, version riêng. Không chọn ASSIGNED_DEFECT cho A và không reset 24 giờ |
| Thiếu đo, ngoài phạm vi, mất coverage, policy bị thu hồi | Không cho sửa trái phép. Hiển thị nguyên nhân đúng |
| Đo đủ vượt ngưỡng | Một referral, không tạo FINISH. PM trả bổ sung thì gửi assessment mới |
| Ảnh sai target, đổi capture ID, trùng ảnh | BE từ chối. App vẫn giữ ảnh đúng để xử lý |
| Rớt mạng sau PUT hoặc complete | Khôi phục đúng session, không tạo file và hồ sơ trùng |
| Mất mạng sau START hoặc gửi một chuỗi nhiều bước | Có trạng thái chờ ACK rõ ràng. Khởi động lại app không mất gói |
| START lần đầu quá hạn, FINISH đến muộn | Phân biệt chặn START và ngoại lệ FINISH. Không tự sửa giờ |
| Chuyển gói sang thiết bị khác | Actor gốc, uploader, grant và receipt được bảo toàn |
| NORMAL dùng lại số đo | Đúng nguồn và ảnh BEFORE/MEASUREMENT. AFTER mới, không thay quyền người cũ |
| Đăng xuất, đổi Crew hoặc project | Không hiện ảnh riêng tư, không tự đồng bộ gói dưới danh tính khác |

## Xử lý lỗi và kiểm tra trước khi bàn giao

| Dấu hiệu | Phản hồi đề xuất |
|---|---|
| 401, 403 | Làm mới phiên theo cơ chế cũ, kiểm role và membership. Không chuyển tài khoản để gửi lại thao tác đang chờ |
| 404 `feature_disabled` | Môi trường chưa bật chức năng. Giữ dữ liệu cục bộ. 404 `not_found` cần kiểm phạm vi/ID, không kết luận cờ tắt |
| 428 `precondition_required`, `concurrency_conflict` | Kiểm key/ETag đúng loại. Đọc lại, cho xem phần thay đổi trước khi người dùng xác nhận lại |
| `idempotency_key_reused`, `origin_content_conflict` | Dừng gửi tự động. Tra kết quả ý định gốc. Không đổi ID để vượt xung đột |
| `published_policy_set_required`, `applicable_policy_required`, `policy_application_ambiguous`, `policy_set_not_active` | Kiểm đúng set, thời hạn, loại lỗi và phạm vi. Không tự chọn policy khác hoặc âm thầm chuyển chế độ |
| `point_subject_changed`, `point_dependency_mismatch`, `point_review_not_current` | GET point, nguồn và task. Kiểm ID mới nhất trước khi cho thao tác |
| `point_admission_denied` | Hiện từng reasonCode. Ví dụ `FIELD_COVERAGE_UNVERIFIED` cần kiểm căn cứ bảo hành/bảo trì, `FIELD_SCOPE_CONFLICT` cần rà phần việc trùng. Không coi là lỗi mạng |
| `point_measurement_sealed`, `point_measurement_not_current`, `point_measurement_already_submitted` | Đọc hồ sơ mới nhất. Chờ PM nếu đang xét, không ghi đè hồ sơ đã nhận |
| `point_source_decision_required`, `point_confirmed_source_scope_mismatch` | Xác minh nguồn, tuyến và loại lỗi trước khi xét kết quả |
| `evidence_scope_mismatch`, `point_evidence_incomplete`, `point_started_evidence_immutable` | Kiểm file đã VERIFIED, target, purpose, checksum, version và capture gốc. Không thay ảnh đã chốt sau START |
| `point_offline_acceptance_required`, `point_offline_timing_exception_required` | PM phải xem bằng chứng và quyết định rõ căn cứ. Không tự tick |
| `point_mixed_transport_not_supported`, `point_offline_time_bounds_unavailable` | Giữ hồ sơ, hiển thị chưa đủ điều kiện xét. Không sửa mốc thiết bị để gửi lại |
| `accepted_measurement_source_required`, `field_point_work_pending` | Kiểm nguồn đã nhận và công việc con còn mở. Không tạo kết quả giả để đóng task |

Lưu mã lỗi đúng chữ hoa/thường, `reasonCodes` nếu có, `correlationId`, thời điểm và ID tài nguyên cần đối chiếu. Không ghi token, cookie, private key, file hoặc URL có chữ ký. Lỗi không nhận diện được thì giữ bản nháp, hiển thị mã đối chiếu, không tự coi đã xong.

### Bằng chứng và giới hạn

BE local đã có 143 test duy nhất đạt, gồm 95 HTTP/contract, 13 SQL và 35 unit. Test dùng ASP.NET Core test host, SQL Server và MinIO cô lập. Có kiểm đến bước nhận lại số đo và sáu ảnh của NORMAL ở PRE_EXECUTION. Chưa xác nhận toàn hành trình mới đến SUP đóng đợt trên ứng dụng, CI phát hành hay production. Checklist trong file này là việc cần nghiệm thu phía client.

Nguồn trong worktree BE R2, đường dẫn tính từ root:

- `RoadGuardSystem.API/Controllers/FieldRepairPointsController.cs`, `RoadGuardSystem.Repositories/Interfaces/Inspections/IFieldPolicyPointRepository.cs` và `IFieldRepairPointRepository.cs` cùng thư mục.
- `RoadGuardSystem.Repositories/Implementations/Inspections/FieldDiscoveryRepository.Policy*.cs`, `FieldPolicyAssignmentAdmission.cs` và `FieldInspectionWorkflowRepository.RepairCapture.cs`.
- `RoadGuardSystem.Repositories/Implementations/Repairs/AcceptedPointMeasurementSource.cs`, `RepairWorkflowRepository.PointMeasurements.cs` và `NormalDispatchRepository.cs`.
- `tests/RoadGuardSystem.ApiTests/Inspections/FieldPolicyPointHttpTests.Online.cs`, `.Batch.cs`, `.Offline.cs` và `FieldPolicyPointHttpTests.cs`.
- `deploy/fe-handoff/openapi.json`, `FIELD-POLICY-POINTS.http` và `FIELD-POLICY-POINTS.postman_collection.json` cùng thư mục. Dùng bản cùng release. Tên màn trong hướng dẫn là gợi ý ghép vào chức năng cũ, chưa kiểm code client.
