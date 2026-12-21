# RoadGuard R2 · Web | PM và Supervisor

**Mục tiêu.** PM chọn cách giao đo, xem từng điểm, xác minh nguồn, duyệt kết quả FastTrack hoặc tiếp nhận số đo cho NORMAL. SUP tiếp tục duyệt NORMAL. Tận dụng trang chính sách, giao đo, kho lỗi, điều phối nhanh, gói sửa và nghiệm thu hiện có.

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


## 2. Ghép chức năng vào Web đang dùng

| Màn hiện có | PM | Supervisor |
|---|---|---|
| Chính sách FastTrack | Giữ draft/publish revision, thêm liên kết revision với đoạn tuyến, phạm vi và thời hạn | Xem set trong dự án được phép, không phát hành hoặc thu hồi thay PM |
| Giao đo, nhóm lỗi và lô đo | Thêm lựa chọn mode, set và preview. Hiển thị lỗi theo từng thành viên | Giữ quyền hiện có, không hiển thị nút ghi của PM |
| Kho lỗi | Hai bộ lọc riêng “Nguồn phát sinh” và “Hồ sơ đo”. Có thể cùng một point nhưng hai quyết định | Không lấy hàng đợi PM để suy số lượng SUP |
| Điều phối nhanh | Xem điều kiện START, xử lý sự cố, duyệt và xác nhận kết quả | GET point chỉ cho kết quả CONFIRMED trong quyền. Không duyệt FastTrack, không gọi history point |
| Gói sửa chữa | Tạo NORMAL từ hồ sơ đo hợp lệ, giao Crew sau phê duyệt | Xét kế hoạch, xác lập grouping context theo quyền, giữ bước đóng đợt NORMAL |
| Chi tiết nhiệm vụ | Hiện từng điểm với nguồn, trạng thái, thời gian và liên kết task cha | Giữ bộ lọc theo quyền, không dựng thêm bản sao nhiệm vụ |

Web cookie giữ Secure/HttpOnly, gửi credentials và cặp CSRF theo client cũ cho request ghi. Không lưu response riêng tư qua cache dùng chung. Sau thao tác thành công, làm mới detail, danh sách đúng project, task/lô và bộ đếm liên quan. Không tự tăng số hoàn tất khi mới nộp.

## 3. PM thiết lập chính sách trước khi giao

### 3.1. Chọn đúng đối tượng

1. Dùng `GET P/repair-policies` và `GET P/repair-policies/revisions/{revisionId}` để tra chính sách. Giữ luồng cũ `POST P/repair-policies/drafts` và `POST P/repair-policies/drafts/{draftId}/publish` khi cần phát hành. Draft ID không thay được revision ID.
2. Trên màn hiện có thêm khối “Phạm vi áp dụng”. Chọn dự án, phiên bản tim tuyến hiện hành, segment, khoảng lý trình, khoảng ngang, thời hạn và revision đã công bố theo loại lỗi. Hiện đơn vị mét. Không lấy mã tuyến thay routeVersionId.
3. `POST P/field-policy-sets` với key. Set là tập liên kết đã phát hành. Không có thao tác sửa đè set.

```json
{
  "originId":"<uuid-set>",
  "name":"Sửa nhỏ tuyến Kênh Đông",
  "effectiveFrom":"<utc-bắt-đầu>",
  "effectiveTo":"<utc-kết-thúc>",
  "rules":[{
    "policyRevisionId":"<revision-đã-publish>",
    "routeVersionId":"<version-tuyến>",
    "segmentId":"<đoạn>",
    "fromMeters":100,"toMeters":200,
    "offsetFromMeters":0,"offsetToMeters":3
  }]
}
```

4. Đọc `id` từ kết quả publish. Tải lại danh sách theo mục 3.2 và dùng `GET P/field-policy-sets/{setId}` để đối chiếu chi tiết trước khi thu hồi hoặc giao việc.
5. Thu hồi bằng `POST P/field-policy-sets/{setId}/revocations`, key + ETag set và `{"reason":"<lý do>"}`. Hiện cảnh báo START mới bị chặn, lịch sử giữ lại. Thu hồi set khác với thu hồi revision.

Chặn trước khi gửi nếu thiếu rule, sai phạm vi hoặc thời hạn. BE xét revision cùng dự án, đã publish, có chỉ tiêu đo, chưa bị thu hồi, đoạn nằm trên tuyến hiện hành. Tránh chồng rule cùng loại lỗi trên cùng đoạn. Với parent NORMAL chưa có intent, BE xét số set hiệu lực của cả dự án lúc ghi B. Không có set thì chỉ đo, đúng một set mới dùng để xét, nhiều set thì báo `policy_application_ambiguous`. Ưu tiên gom nhiều rule vào một set nếu có thể.

### 3.2. Tải danh sách bộ chính sách sau khi mở Web hoặc đổi máy

**Đã có trên BE local R2 bổ sung.** Dùng `GET P/field-policy-sets` với tài khoản PM hoặc Supervisor có quyền dự án. Không cần giữ ID ở localStorage để khôi phục danh sách. Crew không được liệt kê các bộ chính sách toàn dự án, vẫn dùng API chi tiết trong phạm vi nhiệm vụ.

| Query | Cách dùng |
|---|---|
| `state` | Bỏ để xem tất cả. Nhận đúng `ACTIVE`, `SCHEDULED`, `EXPIRED`, `REVOKED` |
| `search` | Tìm chuỗi con theo tên, tối đa 200 ký tự, bỏ khoảng trắng hai đầu, theo collation SQL. URL-encode tiếng Việt |
| `limit` | Mặc định 50, từ 1 đến 100 |
| `afterId` | Bỏ lần đầu. Trang tiếp dùng nguyên `nextAfterId` của trang trước. Không dùng point cursor hoặc UUID rỗng |

Ví dụ `GET /api/v1/projects/{projectId}/field-policy-sets?state=ACTIVE&search=K%C3%AAnh&limit=20`. Không gửi body hoặc If-Match. Khi tải trang quản lý, bỏ state để xem cả bộ chưa có hiệu lực và đã thu hồi. Phản hồi 200, private/no-store, ví dụ minh họa:

```json
{
  "items":[{
    "id":"<set-id>","projectId":"<project>","name":"Kênh Đông",
    "publishedBy":"<pm>","publishedAt":"2026-12-20T00:00:00Z",
    "effectiveFrom":"2026-12-20T00:00:00Z","effectiveTo":"2027-01-31T00:00:00Z",
    "revokedAt":null,
    "rules":[{"policyRevisionId":"<revision>","routeVersionId":"<route>","segmentId":"<segment>","fromMeters":100,"toMeters":200,"offsetFromMeters":0,"offsetToMeters":3}],
    "version":"<raw-version>"
  }],
  "nextAfterId":null,"limit":20,"asOf":"2026-12-21T10:00:00Z"
}
```

1. Màn chính sách gọi khi vào trang hoặc đổi project. Reset trang khi đổi tên tìm kiếm, trạng thái hoặc limit. Chỉ ghép response còn khớp bộ lọc hiện tại. Thứ tự là ID tăng theo SQL, không tự so sánh chuỗi UUID. Không có totalCount. Dừng khi nextAfterId null hoặc vắng. Nếu muốn tải hết, lặp theo token thực tế, chống trùng theo id. Mỗi trang được tính tại thời điểm gọi.
2. Không có trường state trên từng item. Dùng thời gian BE `asOf`, ưu tiên REVOKED khi revokedAt khác null, sau đó SCHEDULED khi asOf trước effectiveFrom, EXPIRED khi asOf từ effectiveTo trở đi, còn lại ACTIVE. Hiện tên, phạm vi, số rule, thời hạn và trạng thái. Hiển thị giờ địa phương, so sánh theo instant.
3. Màn giao đo chỉ lấy ACTIVE, hiển thị tên dễ hiểu và kiểm rule đúng tuyến/đoạn/loại lỗi. Gửi `policySetRevisionId=item.id`. ACTIVE chỉ mô tả thời hạn và thu hồi cấp set. Revision bên trong vẫn có thể không khả dụng, BE kiểm lại khi giao và START. Không tự chọn dòng đầu. Không khóa Chỉ đo khi danh sách rỗng.
4. Tải lại sau publish/revoke, đổi dự án, quay lại từ tab khác hoặc hết hạn. Không dùng ETag danh sách cho revoke. GET chi tiết theo id trước thao tác ghi. Nếu task cũ đã pin set hết hạn, vẫn hiển thị bản đó, không âm thầm đổi sang set mới.
5. 200 với items rỗng khác 404 feature_disabled. 400 khi sai bộ lọc, 403 khi thiếu quyền. Khi gặp 404 trên môi trường cũ, kiểm release/cờ, không xóa form. Không dùng tên set thay cho ID.

**Nghiệm thu Web:** thử tài khoản PM và SUP trên hai máy, tìm tên có dấu, limit=2 với bốn bộ, tải hết không trùng, kiểm bộ đã thu hồi không vào dropdown ACTIVE, chuyển dự án không lộ kết quả cũ và thử giao sau khi set vừa bị thu hồi.

## 4. PM giao đơn và giao lô

Dùng hai lựa chọn rõ ràng. Mặc định UI đề xuất “Chỉ đo” cho task R2 mới. Chỉ chọn “Đo và được sửa nếu đủ điều kiện” khi PM chủ động chọn set hợp lệ. Với task legacy đã tồn tại, giữ nguyên dữ liệu. Không suy quyền từ `taskMode` cũ.

### 4.1. Giao đơn

`POST P/field-inspection-tasks` với key. Ví dụ cho Defect nguồn Reporter đã được chấp nhận. Giá trị `requiredMeasurementType` là enum của task, không cố định 1 cho mọi lỗi.

```json
{
  "defectId":"<defect>", "defectVersion":"<version-defect>",
  "sourceKind":"REPORTER", "routeVersionId":"<route-version>",
  "segmentSetId":"<segment-set>", "purpose":"PRE_MEASUREMENT",
  "requiredMeasurementType":1,
  "measurementScope":"{\"physicalRoadId\":\"<road>\",\"routeVersionId\":\"<route-version>\",\"segmentSetId\":\"<segment-set>\",\"segmentId\":\"<segment>\",\"fromMeters\":110,\"toMeters\":115,\"offsetFromMeters\":0.5,\"offsetToMeters\":1.5}",
  "assignedToUserId":"<crew-user-id>", "dueAt":"<utc-hạn-giao>",
  "measurementExecutionMode":"POLICY_CONDITIONAL_REPAIR",
  "policySetRevisionId":"<set-id>"
}
```

`measurementScope` là chuỗi JSON, dùng JSON.stringify đúng một lần trên object trước khi serialize request. Bốn ID phải cùng ngữ cảnh và phạm vi nằm trọn trong rule. Dùng userId Crew, không dùng membershipId. Với MEASURE_ONLY bỏ policySetRevisionId. Với client cũ bỏ cả hai trường mới. GET T kiểm `measurementExecutionMode` và `policySetRevisionId` khi tải lại.

### 4.2. Giao nhiều điểm và lô bổ sung

- `GET P/defect-groups/{groupId}` lấy thành viên và ETag nhóm hiện tại. Thành viên phải có Defect thật, chưa lấy observation chờ xác minh làm Defect.
- `POST P/defect-groups/{groupId}/measurement-batches/preview` rồi `POST P/defect-groups/{groupId}/measurement-batches`. Giữ quy ước header của màn nhóm. Dispatch dùng key riêng và If-Match nhóm. Preview không tạo task, không dùng kết quả preview thay kiểm tra khi ghi.
- Body chung gồm `assignedToUserId, dueAt, measurementExecutionMode, policySetRevisionId, items[]`. Mỗi item lấy `defectId, defectVersion, sourceKind, routeVersionId, segmentSetId, purpose, requiredMeasurementType, measurementScope` của chính lỗi đó. Không mặc định cùng phạm vi hoặc loại lỗi cho mọi thành viên. Nếu cần hai mode thì chia lô.
- Một item không hợp lệ thì không tạo dở lô. Hiện lỗi và giữ lựa chọn để PM sửa. Thành công lưu `id` của lô cùng `items[].fieldTaskId, defectId, measurementExecutionMode, policySetRevisionId`. GET `P/measurement-batches/{batchId}` và `P/measurement-batches/{batchId}/history`.
- Thêm lỗi sau khi giao bằng `POST P/defect-groups/{groupId}/members` với `defects:[{defectId,defectVersion}]`, tải lại ETag nhóm, dispatch chỉ item mới kèm `parentBatchId` là lô trước. Không tạo lại các task đã giao. Không đưa lô về 0 khi có điểm mới.

## 5. Kho lỗi và hàng chờ PM

**Ba quyết định độc lập.** Nhận nguồn tạo/liên kết Defect. Nhận số đo cho phép dùng làm nguồn NORMAL. Nghiệm thu sửa xác nhận kết quả đã thi công. Không chạy dây chuyền cả ba từ một nút.

### 5.1. Nguồn phát sinh

Tải point flow 3 đã nộp, lọc `subjectKind=DISCOVERED_SOURCE` và `sourceState=PENDING_PM` ở client. Query `state` lọc trạng thái point, không lọc sourceState. PM không xem nguồn DRAFT. Hiện ảnh gốc, vị trí quan sát, loại lỗi, thời điểm, task cha và Defect ứng viên. Nếu thiếu ảnh hoặc vị trí thì yêu cầu bổ sung.

`POST P/field-observations/{observationId}/decisions` với ID nguồn từ `subjectVersion.id`, If-Match từ `sourceVersion`. Ví dụ:

```json
{"originId":"<uuid>","decision":"KEEP_NEW","reason":"Đã đối chiếu đúng hư hỏng độc lập trên đoạn tuyến","defectId":null}
```

`LINK_EXISTING` gửi thêm defectId thật và defectVersion mới nhất của đích. `REQUEST_SUPPLEMENT`, `REJECT` cần lý do cụ thể. GET lại B sau quyết định. Không dùng ETag nguồn để duyệt point. Nếu cần sửa quyết định, `POST B/source-corrections` dùng version point, body có `originId, supersedesDecisionId, action, reason, sourceVersion` và thông tin đích khi cần. Không thay ngầm nguồn đã thi công. Nếu đã START, xử lý sự cố/dừng theo trạng thái trước. Không chỉnh nguồn kết quả đã CONFIRMED.

### 5.2. Duyệt số đo chuyển NORMAL

`GET P/field-repair-points?flowVersion=3&state=NORMAL_REFERRED&limit=50`. Dùng tab trong Kho lỗi. Có thể thêm parentTaskId. Lọc theo `normalReferral.state` trên từng trang. Không hiển thị số dòng của một trang như tổng toàn dự án.

| Hồ sơ đo | Hành động |
|---|---|
| PENDING_REVIEW | GET B, đối chiếu latestAssessmentId với normalReferral.assessmentId, nguồn, scope, số đo và ảnh. Cho xét khi còn hiện hành |
| SUPPLEMENT_REQUIRED / REJECTED | Hiển thị lý do, đợi assessment mới nếu Crew còn quyền. Không ghi đè bản trước |
| ACCEPTED | Mở “Dùng số đo lập gói NORMAL” khi có Defect thật, nguồn còn hợp lệ, phiên bản và hash đầy đủ |

`POST B/measurement-reviews` dùng If-Match point. Ví dụ:

```json
{
  "originId":"<uuid>", "measuredSubmissionId":"<normalReferral.id>",
  "decision":"CONFIRM",
  "subjectVersion":{"kind":"ASSIGNED_DEFECT","id":"<defect>","version":"<version>"},
  "reason":"Đã đối chiếu số đo với ảnh và phạm vi nghĩa vụ"
}
```

Gửi nguyên subjectVersion mới đọc, kể cả khi kind là DISCOVERED_SOURCE. Các lựa chọn khác là REQUEST_SUPPLEMENT và REJECT. Khi nguồn còn pending, chưa cho CONFIRM. GET B lại sau lệnh. Hồ sơ đang chờ hoặc đã nhận bị khóa đánh giá lại. PM có thể xét hồ sơ lưu hợp lệ sau đổi người hoặc hết task, không phục hồi quyền START.

## 6. PM nghiệm thu FastTrack và xử lý sự cố

1. `GET P/field-repair-points?flowVersion=3&state=PENDING_REVIEW`. Tách dòng có latestReviewId đang chờ final khỏi dòng chưa xét. Mở GET B và history, chọn đúng entry `latestSubmissionId` để xem AFTER. Ảnh trong measurement là ảnh giai đoạn đo. Dùng viewer tệp riêng tư hiện có, không dựng URL bucket.
2. Kiểm nguồn nếu B phát sinh, vị trí, phạm vi, ảnh BEFORE/MEASUREMENT/AFTER, mốc nhận START/FINISH và thời gian khai. `POST B/reviews` với If-Match point.

```json
{"originId":"<uuid>","submissionId":"<latestSubmissionId>","decision":"ACCEPT","reason":"Đã kiểm tra nguồn và kết quả sửa tại đúng vị trí"}
```

3. `ACCEPT` giữ PENDING_REVIEW và sinh latestReviewId. GET lại point. `POST B/final-confirmation` với ETag mới và `{"originId":"<uuid-mới>","reviewId":"<latestReviewId>","reason":"<lý do xác nhận>"}`. Chỉ hiển thị hoàn tất điểm khi đọc được CONFIRMED. PM thực hiện bước này, SUP không có nút final FastTrack.
4. `REQUEST_SUPPLEMENT` → SUPPLEMENT_REQUIRED, đợi lần nộp mới. `REJECT` → INCIDENT_REVIEW. Sau thay đổi, không dùng ID review cũ.
5. Khi cần dừng điểm đã START, `POST B/stop-orders` với `originId, startOriginId, reason`. Tại INCIDENT_REVIEW, đọc history lấy ID entry INCIDENT, STOP_ORDER hoặc RESULT_REJECTED. `POST B/dispositions` gồm `originId, incidentId, disposition, reason, sourceVersion`. NORMAL_REQUIRED cần nguồn đã được nhận. SOURCE_REJECTED cần nguồn thực sự bị từ chối và chưa có Defect. Không nhầm với referral trước START. Nếu thiếu sourceVersion cho điểm đã giao, không tự bịa giá trị, đối chiếu contract trước khi bật nút.

### 6.1. Bằng chứng có chữ ký

- ONLINE_SERVER_OBSERVED dùng review thường. Không gửi offlineAcceptance cho online, REJECT hay REQUEST_SUPPLEMENT.
- OFFLINE_UNCERTAIN hiển thị riêng giờ Crew khai và mốc BE nhận. Yêu cầu PM tự tick từng xác nhận sau khi xem bằng chứng. Lý do có ít nhất 10 ký tự chữ/số, tối đa 1.000 ký tự cho review point. Chỉ đính kèm object dưới vào request ACCEPT khi PM đã thực sự đánh dấu đủ.

```json
{
  "offlineAcceptance":{
    "basis":"FT_SIGNED_EVIDENCE_REVIEW_V1",
    "evidenceReviewed":true,
    "originalTimeUnverifiedAcknowledged":true,
    "afterEvidenceConfirmed":true,
    "authorizationWindowReviewed":true
  }
}
```

- Nếu BE yêu cầu ngoại lệ do FINISH đến muộn, hiện cảnh báo riêng. Chỉ khi PM đồng ý rõ ràng, dùng `basis=FT_RECONCILED_EVIDENCE_REVIEW_V2` và thêm `timingExceptionAcknowledged=true` cùng bốn xác nhận trên. Tạo ý định mới vì body thay đổi. Không tự thử lại bằng V2.
- Không biến giờ đã khai thành giờ xác minh. Thiếu receipt, khác thiết bị, mixed transport hoặc START đầu tiên nằm ngoài quyền gốc không thể hợp thức hóa bằng các checkbox.

## 7. NORMAL từ số đo được chấp nhận

Khi mở từ hồ sơ, dựng `measuredSource` từ GET B mới nhất. Giữ nguyên cùng object qua các bước dùng nguồn.

```json
{"kind":"POINT_MEASUREMENT","id":"<normalReferral.id>","version":"<normalReferral.version>","contentHash":"<normalReferral.contentHash>"}
```

| Thứ tự | Vai trò và API | Dữ liệu phải giữ |
|---|---|---|
| 1 | PM `POST P/repair-packages` | If-Match Defect, defectId, defectVersion, reason, obligations với kind FORMAL_REPAIR, mandatory, scope thực và reason |
| 2 | PM `POST P/repair-packages/{packageId}/items` | ETag package, obligationId, mode NORMAL, repairPlan, checklistVersion, reason, measuredSource |
| 3 | SUP `POST I/approve` | ETag item và reason. Kiểm nguồn số đo cùng phạm vi, không bỏ phê duyệt |
| 4 | SUP `POST I/grouping-contexts` | ETag item hiện hành, expectedLatestContextId, roadPart, methodCode, isUrgent, reason. Khi dùng measuredSource, gửi sourceSubmissionId UUID toàn số 0 và sourceHash chuỗi rỗng theo DTO này |
| 5 | PM `POST I/assign` | ETag item. Body task và reason theo NORMAL cũ, task.purpose=POST_REPAIR, đúng Crew và hạn. Nhận taskId mới. Giữ nhánh giao nhóm hiện có nếu dùng |
| 6 | Crew nhận kế hoạch | Có thể nhận lại số đo và ảnh ở PRE_EXECUTION. AFTER chụp mới. Giữ REPAIR_CLAIM, POST_REPAIR, PM review và SUP final của NORMAL |

Không thay measuredSource.id bằng assessmentId hoặc pointId. Với nguồn FIELD cũ giữ sourceSubmissionId/sourceHash cũ và bỏ measuredSource. Khi scope, nguồn, geometry hoặc checksum đã đổi thì tải lại và xét lại. Không giả số đo bằng 0. SUP không có quyền lấy hồ sơ chờ PM từ GET B, nên không xây bước SUP dựa trên việc gọi lại hàng chờ PM. Kiểm readback gói/context thật với tài khoản SUP. Nếu thiếu pin sau tải lại, khóa thao tác phụ thuộc và ghi rõ response còn thiếu cho BE, không lấy cache PM để vượt quyền.

## 8. Kịch bản nghiệm thu Web

| Thao tác | Kết quả cần thấy |
|---|---|
| Cờ tắt hoặc project khác | Màn cũ vẫn dùng được. Không lộ dữ liệu dự án trước |
| Chưa có policy | Giao chỉ đo được. Giao conditional bị chặn rõ lý do |
| Lô có một item sai phạm vi | Không phát sinh lô dở, không mất lựa chọn |
| Gửi lại cùng key sau timeout, sau đó thêm C | Một lô gốc và một lô bổ sung chỉ có C |
| A đang sửa, C chưa bắt đầu | Hiển thị độc lập, không chờ cả lô |
| B chưa duyệt nguồn | Không ACCEPT kết quả, sau KEEP_NEW đọc lại phiên bản rồi xét |
| C vượt ngưỡng | Chờ PM, nhận đo, lập gói, SUP duyệt, giao task, không sinh FIELD Completed giả |
| PM ACCEPT nhưng chưa final | Vẫn có bước xác nhận. SUP không thể bấm thay |
| Hai tab cùng duyệt | Tab cũ bị chặn, tải lại, không thực hiện hai lần |
| Offline FINISH đến muộn | Không tự tick hoặc gắn giờ xác minh. PM đọc ngoại lệ và chủ động chọn |
| Reload, đổi vai trò, đổi dự án | Không trộn cursor, sourceVersion hoặc dữ liệu riêng tư |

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

Riêng lần bổ sung GET danh sách đã kiểm HTTP trên SQL cô lập và contract, gồm quyền truy cập, lọc, tìm kiếm, phân trang và anonymous/invalid bearer. Lượt R2 trước đó có 143 test duy nhất đạt, gồm 95 HTTP/contract, 13 SQL và 35 unit. Test dùng ASP.NET Core test host, SQL Server và MinIO cô lập. Có kiểm đến bước nhận lại số đo và sáu ảnh của NORMAL ở PRE_EXECUTION. Chưa xác nhận toàn hành trình mới đến SUP đóng đợt trên ứng dụng, CI phát hành hay production. Checklist trong file này là việc cần nghiệm thu phía client.

Nguồn trong worktree BE R2, đường dẫn tính từ root:

- `RoadGuardSystem.API/Controllers/FieldRepairPointsController.cs`, `RoadGuardSystem.Repositories/Interfaces/Inspections/IFieldPolicyPointRepository.cs` và `IFieldRepairPointRepository.cs` cùng thư mục.
- `RoadGuardSystem.Repositories/Implementations/Inspections/FieldDiscoveryRepository.Policy*.cs`, `FieldPolicyAssignmentAdmission.cs` và `FieldInspectionWorkflowRepository.RepairCapture.cs`.
- `RoadGuardSystem.Repositories/Implementations/Repairs/AcceptedPointMeasurementSource.cs`, `RepairWorkflowRepository.PointMeasurements.cs` và `NormalDispatchRepository.cs`.
- `tests/RoadGuardSystem.ApiTests/Inspections/FieldPolicyPointHttpTests.Online.cs`, `.Batch.cs`, `.Offline.cs` và `FieldPolicyPointHttpTests.cs`.
- `deploy/fe-handoff/openapi.json`, `FIELD-POLICY-POINTS.http` và `FIELD-POLICY-POINTS.postman_collection.json` cùng thư mục. Dùng bản cùng release. Tên màn trong hướng dẫn là gợi ý ghép vào chức năng cũ, chưa kiểm code client.

- Bổ sung cho Web · `RoadGuardSystem.BusinessObjects/Repairs/FastTrackOfflineReview.cs`, `RoadGuardSystem.API/Controllers/DefectGroupsController.cs` và `RoadGuardSystem.Repositories/Interfaces/Repairs/INormalDispatchRepository.cs`.
`r`n## 8. NORMAL repair lot approval and Crew dispatch`r`n`r`nStatus: CURRENT_VERIFIED in local source and isolated SQL HTTP tests. The feature is gated by Features:NormalRepairLotsEnabled and requires effective project catalog entries. It is not deployed.

## Existing screens to reuse

Use the current measurement-batch and repair-package screens. Add a lot tab or modal and keep the existing cookie, CSRF, ETag and idempotency helpers. Do not refactor navigation or replace the offline workflow.

## Endpoints

Base P=/api/v1/projects/{projectId}.

| Action | Method | Path | Role | Headers |
|---|---|---|---|---|
| Catalog | GET | P/normal-repair-options | PM/SUP | cookie + CSRF |
| Preview | POST | P/normal-repair-lots/preview | PM | cookie + CSRF |
| Submit | POST | P/normal-repair-lots | PM | Idempotency-Key |
| Queue/list | GET | P/normal-repair-lots?state=PENDING_APPROVAL&limit=20 | PM/SUP | cookie |
| Detail | GET | P/normal-repair-lots/{lotId} | PM/SUP | cookie |
| Return | POST | P/normal-repair-lots/{lotId}/request-revision | SUP | Idempotency-Key, If-Match |
| Revise | POST | P/normal-repair-lots/{lotId}/revisions | PM | Idempotency-Key, If-Match |
| Approve | POST | P/normal-repair-lots/{lotId}/approve | SUP | Idempotency-Key, If-Match |
| Dispatch | POST | P/normal-repair-lots/{lotId}/dispatches | PM | Idempotency-Key, If-Match |
| Reconciliation | GET | P/measurement-batches/{batchId}/normal-reconciliation | PM/SUP | cookie |

Every write uses a fresh key for a new intent. On timeout, retry the exact same body, key and ETag. Never create a new key until GET detail proves the first call did not commit.

## PM flow

1. Open the existing measurement batch and call reconciliation or preview.
2. Select 2–100 distinct batch items. Show each source kind, hash, version, chainage, defect status, route/scope, road part and method.
3. Choose a common catalog option and allow a per-point override. Do not invent MAIN, PATCH, chainage 0, source hash or scope.
4. Disable Submit while blockingReasons is non-empty. Send the returned previewHash unchanged.
5. After submit, store lotId, revision, ETag and state PENDING_APPROVAL.
6. After SUP approval, GET detail. Show approvedCount/memberCount, READY_TO_DISPATCH, and dispatch only when allowedActions contains it.
7. Dispatch only with Crew, future UTC dueAt, and instructions. The response is COMMITTED with intentId and groupId.
8. Refresh detail after timeout. Do not show assigned until detail or progress confirms it.

## SUP flow

Queue only shows the latest revision. Open one lot, review all member evidence and the combined plan, then either approve once with { "reason": "..." } or return the whole revision. affectedMemberIds contains batch item IDs. SUP does not enter technical codes or create a group manually.

## Response and errors

Use blockingReasons per member. Handle 403 role/scope, 404 feature_disabled or missing data, 409 business conflict/idempotency/rollback, 412 stale ETag and 428 missing precondition. Keep private/no-store responses. Do not expose credentials, signed URLs, or private keys.

## Acceptance examples

A valid three-point run returns PENDING_APPROVAL, then one approval returns READY_TO_DISPATCH with 3 contexts, 3 approved items and one group, then one dispatch returns 3 separate Crew tasks. A 100-point run is accepted only if all points pass source/version/scope checks. A returned revision keeps the old revision readable and requires a full new proposal. Offline V1–V4 and FastTrack R2 remain unchanged.
