# Defect Group và lô đo — bàn giao Web/Mobile

Baseline tích hợp: `4db6bad996e67854f971a5c4031c571eb88988ea` + diff task `codex/defect-group-batch`. Phần BE local và kiểm tập trung đã hoàn tất: 101 test riêng biệt đạt, không skip; được phép đưa lên develop; chưa triển khai Ubuntu. Nghiệm thu UI/Web/Android và CI mới vẫn chưa xác minh. Không dùng SHA baseline để khẳng định server có tính năng.

## 1. Phạm vi và nguyên tắc

Một **nhóm lỗi** là nhãn tổ chức các Defect trong cùng dự án. Một **lô đo** là snapshot giao nhiều task FIELD độc lập trong một transaction. A/B/C/D không dùng chung hồ sơ ảnh/số đo/submission/review. Nhóm không cấp quyền FastTrack, không tự công bố Reporter và không tự đóng Defect/Case.

- Tận dụng API Defect/FIELD/source discovery/repair/NORMAL/FastTrack/Case hiện có.
- Mỗi task mới vẫn có `MEASURE_ONLY`, assignee, assignment, source và geometry/version riêng; không sửa offline protocol hoặc bytes đã ký.
- Preview chỉ đọc/khóa và kiểm điều kiện. Nó không giữ chỗ hay tạo task/outbox.
- Dispatch **atomic all-or-none**, không có partial success hoặc command 202. Một điểm lỗi thì toàn bộ batch/task/outbox/receipt của lần đó rollback. Trả `details.defectId` nếu lỗi thuộc một điểm.
- Cấm dispatch khi điểm đang có FIELD chưa kết thúc. Không tự nhận task đang mở vào lô, không tự cancel/reassign nó. Dùng workflow FIELD xử lý trước rồi preview lại.
- Task cũ không có group/batch vẫn dùng bình thường. Không backfill dữ liệu giả.

## 2. Bật/tắt và xác thực

`Features:DefectGroupsEnabled` mặc định **false**. Local test phải bật rõ ràng, ví dụ cấu hình riêng hoặc biến `Features__DefectGroupsEnabled=true`; không commit credential/config runtime. Feature tắt trả `404 feature_disabled` sau middleware xác thực. Không bật cấu hình trên Ubuntu trong task này.

Bearer hoặc Web cookie theo cơ chế hiện có. Cookie POST phải có token CSRF hợp lệ; giữ Secure/HttpOnly. GET không gửi mutation headers. API luôn trả `Cache-Control: no-store` cho kết quả qua service.

| Actor | Quyền |
|---|---|
| PM hiện hành của dự án | Tạo nhóm; add/remove; close; preview/dispatch; đọc group/batch/history |
| Supervisor hiện hành | Đọc group/batch/history; không sửa nhóm hoặc giao lô |
| Crew hiện hành trong dự án | Chỉ list/detail batch có task đang được phân công; chỉ thấy item mình đang giữ |
| Reporter/role khác | Không truy cập group/batch; vẫn đọc Report/publication qua API riêng đúng quyền |

Đổi người bằng API FIELD `reassign`: Crew mới được thấy item, Crew cũ mất item đó. `assignedCrewId` trên batch là snapshot lúc giao, không phải quyền hiện tại. Body không thể thay membership/actor/role của server. Replay cũng kiểm lại quyền hiện tại; token chưa hết hạn không giữ quyền đã thu hồi.

## 3. API mới

Tiền tố: `/api/v1/projects/{projectId}`. GUID trong route là ID thật. Đây là contract additive; không thay API FIELD cũ.

| Method | Path sau tiền tố | Actor | Precondition |
|---|---|---|---|
| POST | `/defect-groups` | PM | Idempotency-Key |
| GET | `/defect-groups` | PM/SUP | afterId?, limit=50 (1–100) |
| GET | `/defect-groups/{groupId}` | PM/SUP | Không có |
| POST | `/defect-groups/{groupId}/members` | PM | Key + If-Match group |
| POST | `/defect-groups/{groupId}/members/{defectId}/remove` | PM | Key + If-Match group |
| POST | `/defect-groups/{groupId}/close` | PM | Key + If-Match group |
| GET | `/defect-groups/{groupId}/history` | PM/SUP | afterId?, limit |
| POST | `/defect-groups/{groupId}/measurement-batches/preview` | PM | If-Match group; không cần Key |
| POST | `/defect-groups/{groupId}/measurement-batches` | PM | Key + If-Match group |
| GET | `/measurement-batches` | PM/SUP/Crew | groupId?, afterId?, limit |
| GET | `/measurement-batches/{batchId}` | PM/SUP/Crew | Không có |
| GET | `/measurement-batches/{batchId}/history` | PM/SUP | afterId?, limit |

Trang trả `{items, nextCursor}`; nextCursor là GUID cuối khi có trang kế, ngược lại null. Gửi bằng `afterId`, giữ filter dự án/group. Sắp xếp SQL Guid tăng dần, **không phải thứ tự thời gian**. Không dùng cursor qua dự án để suy ra quyền. Các history row có `occurredAt` để trình bày thời điểm.

## 4. Tạo/thay đổi nhóm

```json
{
  "displayName": "Nhóm mặt đường A–D",
  "defects": [{"defectId": "<guid>", "defectVersion": "<current-base64-rowversion>"}]
}
```

`displayName` trim, 1–200 ký tự. Mỗi lần add/create 1–100 Defect phân biệt, cùng dự án và đúng version mới nhất. Nhóm được phép giữ hồ sơ chưa đủ điều kiện FIELD; **thêm nhóm không đồng nghĩa được giao đo**. Dispatch còn kiểm source/status OPEN/geometry/crew/policy theo FIELD hiện hành.

Add: `{ "defects": [...] }`. Remove/close: `{ "reason": "<lý do 1–2000 ký tự>" }`. Remove là soft delete của member, không xóa Defect, task hoặc snapshot batch. Có thể thêm lại với version hiện tại; history giữ cả hai vòng. Group ACTIVE mới cho phép add/remove/dispatch. Close yêu cầu mọi task đã liên kết Completed hoặc Cancelled; task Rejected phải được xử lý qua FIELD trước, không lặng lẽ coi hoàn tất. Group không tự đóng theo tiến độ; đóng group không đóng Case/Defect.

Group detail: `id,projectId,displayName,status,createdAt,closedAt,version,members,batchIds,workflowLinks`. Member giữ `defectVersionAtAdd`, currentDefectVersion (JSON base64), removedAt/reason, defectStatus; lịch sử member cũ không biến mất. Version group từ `ETag` dùng nguyên cặp dấu ngoặc kép cho If-Match.

`workflowLinks` chỉ là các reference hiện có: repairLinks (package/item/Defect/mode/state/path), dispatchLinks (NORMAL group/package/item/activeReservation), caseLinks (Defect/Case/Report đang liên kết), publicationLinks (Case publication liên quan). Không trả ảnh/token/signed URL. Đi theo API gốc để đọc dữ liệu mới nhất; API đích vẫn kiểm quyền riêng. Không dùng nhóm làm đường vòng công bố.

## 5. Preview/giao lô

Cùng một body dùng cho hai endpoint. Không tự suy luận Survey/geometry từ nhãn UI:

```json
{
  "assignedToUserId": "<crew-user-id>",
  "dueAt": "<RFC3339 tương lai>",
  "instructions": "Đo từng điểm riêng",
  "parentBatchId": null,
  "items": [{
    "defectId": "<guid>", "defectVersion": "<current-version>",
    "surveyId": null, "sourceKind": "REPORTER",
    "routeVersionId": "<guid>", "segmentSetId": "<guid-or-null>",
    "layoutRevisionId": null, "slabId": null,
    "purpose": "PRE_MEASUREMENT", "requiredMeasurementType": 4,
    "measurementScope": "{}", "instructions": null,
    "mapPublicationId": null, "crsProfileRevisionId": null,
    "fieldDiscoveryId": null
  }]
}
```

Đây là shape mẫu, không phải dữ liệu đủ để gọi API. Measurement scope và tất cả pin phải lấy từ readback thực, qua validator FIELD. Request unknown fields bị từ chối. 1–100 item không trùng; tất cả là active member. Thời hạn tương lai, Crew active/current trong dự án. `instructions` tối đa 2000; point instructions null thì dùng instructions chung.

`requiredMeasurementType`: 1 DepressionDepth, 2 SlabFaultingHeight, 3 ShoulderErosionExtent, 4 Area, 5 DepressionLength, 6 DepressionWidth. Purpose/source/pins phải theo FIELD contract. REPORTER cần source decision hợp lệ; SURVEY cần Survey và AI source hợp lệ; FIELD_OBSERVATION cần FieldDiscoveryId cùng dự án/Defect và state được workflow gốc chấp nhận. Không đổi TEST_ONLY/UNKNOWN thành dữ liệu thực.

Preview 200: `{groupId,groupVersion,items:[{defectId,eligible,status,reasonCode}]}`. Không có task ID. PM xem lý do từng điểm. Sau preview cần dispatch bằng group ETag và input hiện tại; server kiểm lại toàn bộ, không tin eligible cũ.

Dispatch 201: batch có `id,projectId,groupId,parentBatchId,assignedCrewId,dueAt,instructions,createdAt,version,progressScope,progress,items`. Item có `id,defectId,fieldTaskId,defectVersionAtDispatch,status,requiredMeasurementType,measurementScope,instructions,version,purpose,sourceKind,fieldDiscoveryId,assignedToUserId,fieldTaskPath,defectPath`. Item version là version task hiện tại; batch version là version snapshot không đổi. ETag batch không dùng cho command group; luôn GET group lấy ETag khi đổi nhóm/giao tiếp.

## 6. Retry, concurrency và lỗi

- Key 1–150 printable ASCII; giữ key + body + route + If-Match nguyên vẹn khi retry sau timeout. Cùng actor/project/action/key với fingerprint giống nhau trả 200 cùng batch/task/receipt; không tạo task mới.
- `Idempotency-Replayed` true/false trên thành công. Receipt trả **outcome của lần commit gốc**, không thay bằng progress hiện tại; GET detail để refresh.
- Đổi body/route/group/expectedVersion với cùng key: 409 `idempotency_key_reused`. Khi người dùng tạo ý định mới, lấy version mới và key mới.
- Dispatch thiếu header: 428; weak/multiple/malformed If-Match: 400; stale group: 412. Không gửi `*`.
- Nếu chưa biết request timeout có commit chưa, retry cùng key/input cũ; không đổi ngay key vì có thể tạo thao tác khác.
- Atomic failure theo điểm: problem+json có `code,correlationId,details.defectId`; không báo cả lô đã giao. Existing task khác không bị rollback/xóa.
- Một số mã: `defect_version_conflict`, `member_already_present`, `defect_not_group_member`, `parent_batch_mismatch`, `field_task_already_open`, `source_not_ready`, `assignee_not_authorized`, `group_closed`, `group_has_open_tasks`, `due_at_must_be_future`. FIELD errors giữ nguyên; 403/404 không suy đoán hồ sơ tồn tại.

## 7. Lô bổ sung E và tiến độ

E vẫn phải được tạo/đối chiếu qua source discovery hiện có. PM KEEP_NEW tạo Defect E thật; LINK_EXISTING gắn vào B và không tự sinh member mới. Sau đó add E với version hiện tại; tạo lô mới gồm E và `parentBatchId=M01`. Parent phải cùng project/group. M01 giữ A/B/C/D; M02 giữ E, không nhập mẫu số của hai lô.

Batch immutable; không có endpoint sửa item đã giao. Sửa người/hạn/quy trình task bằng API FIELD được hỗ trợ, không sửa snapshot batch. Không tự retry task ACK bằng batch dispatch khác.

Progress đọc từ FIELD, không lấy trạng thái cục bộ của app:

| Field | Ý nghĩa |
|---|---|
| assignedCount | Số task trong snapshot hoặc số task visible với Crew |
| submittedCount | Task đã có ít nhất một submission thật, kể cả đang cần bổ sung |
| pmReviewedCount | Task có review PM thật, gồm SUPPLEMENT/REJECT |
| pmConfirmedCount/completedCount | Task FIELD ở trạng thái Completed; không phải đã hoàn tất sửa chữa/đóng Defect |
| reworkCount | Task hiện SupplementRequired |
| cancelledCount | Task hiện Cancelled; không được cộng completed |

PM/SUP có `progressScope=ENTIRE_BATCH`; Crew `VISIBLE_TASKS`. Tổng hợp nhiều batch phải giữ phạm vi, không tính một Defect ở hai vòng đo thành hai lỗi đã sửa. Full Signed/visitObservation không ảnh/số đo vẫn giữ giới hạn nghiệp vụ cũ; group không làm nó READY hoặc cho ACCEPT.

## 8. Web và Mobile triển khai

Web: tận dụng chọn Defect → tạo nhóm → GET detail → preview → hiển thị từng lý do → dispatch → mở batch/task/repair/Case gốc. Supervisor chỉ đọc group; các lệnh NORMAL/closeout vẫn theo quyền cũ. Không biến group close thành nghiệp vụ nghiệm thu.

Mobile: thêm list batch theo project, detail hiển thị items current-assigned; đi vào màn task FIELD cũ bằng fieldTaskId. Giữ tab task đơn cũ. Persist batch metadata bổ trợ, giữ source/snapshot/offline queue do protocol gốc quản lý. Không thêm command ký kiểu BATCH_START/BATCH_SUBMIT; mỗi task/submission/upload vẫn đúng target và version riêng. Khi đổi Crew phải refresh quyền, không sử dụng original assignedCrewId để mở task đã mất quyền. Lô bổ sung hiển thị parentBatchId, không thay lô đã cache.

Ảnh/upload: dùng API/file workflow hiện có, correct purpose + task target; chờ VERIFIED theo contract. Storage PUT không có Bearer/cookie API, không đổi URL đã ký. Không public hóa bucket. File/receipt/version của A không dùng cho B.

## 9. Migration, kiểm chứng và giới hạn

Migration additive `20261220112707_DefectGroupMeasurementBatch`; không sửa migration đã áp dụng cũ. Unique active group/Defect, unique batch/Defect và unique task binding; FK Restrict; snapshot batch/item/history có trigger immutable. Downgrade chặn 53291 nếu có group, giữ nguyên dữ liệu. Script upgrade và empty-only downgrade được xuất từ IMigrator và kiểm trên SQL cô lập tại `artifacts/defect-group-batch/migration/`. Script tuyến tính từ migration trước, không phải công cụ reset hay script idempotent tùy ý.

Không lấy schema/health PASS làm nghiệm thu Mobile/Web. SQL và HTTP host trong test là thật; storage stubs của các regression cũ chỉ là MOCK_VERIFIED, không chứng minh upload MinIO thật. Kết quả: 83 API regression + 12 anonymous boundary + 3 Crew source regression + 2 runtime/OpenAPI inventory + 1 SQL inventory = 101 identity không trùng; 1 contract test được chạy lại nhưng không cộng thêm. Discovery khớp 1.996 API / 931 SQL identity. Bằng chứng test cuối và hai self-review được ghi trong [spec](../../planning/development/DEFECT-GROUP-MEASUREMENT-BATCH-BE-PLAN.md). External Web/Android, live storage và rollout vẫn chưa nghiệm thu trong task này. Source plan cũ giữ ở phần historical, các quyết định hiện hành ở đầu spec.

## 10. Tệp tích hợp và lời gửi nhóm

- [OpenAPI local](openapi.json), 12 operation của feature được đối chiếu runtime; giữ snapshot của operation cũ ngoài phạm vi. Không khẳng định toàn bộ snapshot cũ tương đương runtime hay server đã nhận code.
- [Postman riêng cho feature](DEFECT-GROUP-MEASUREMENT-BATCH.postman_collection.json), dùng variables/credential local, không có secret trong file.
- [HTTP examples](DEFECT-GROUP-MEASUREMENT-BATCH.http), điền ID/version từ readback, không dùng placeholder để thao tác server.

**Tin nhắn soạn sẵn, chưa gửi:** BE bổ sung nhóm Defect và lô đo atomic, tái sử dụng từng task FIELD độc lập. Web dùng preview/dispatch và ETag group; Mobile mở từng task qua fieldTaskId, giữ nguyên offline/upload cũ. Lô bổ sung E tách khỏi mẫu số A/B/C/D. Bản source được bàn giao qua develop, chưa cập nhật Ubuntu; nhóm tích hợp sau khi nhận đúng source/contract và môi trường bật feature. Không xem progress FIELD là nghiệm thu sửa chữa hoặc tự cấp FastTrack.
