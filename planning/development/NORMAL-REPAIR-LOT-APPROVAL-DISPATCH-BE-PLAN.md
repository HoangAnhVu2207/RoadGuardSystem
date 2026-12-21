# RoadGuard BE · Duyệt một lần và giao cả lô NORMAL

**CURRENT_VERIFIED · Đã triển khai local, chưa push/deploy.** Phạm vi lập kế hoạch dựa trên `ROADGUARD-BE-NORMAL-DUYET-LO-GIAO-CREW.md` của Web và worktree `codex/defect-group-batch` trên nền `9213841e3821d0925b672c15036d80df8147f41c` có WIP R2. Không dùng SHA nền làm bằng chứng R2 đã phát hành. Không truy cập Ubuntu hoặc ghi hồ sơ mẫu.

## 1. Kết luận và cách dùng màn hiện có

Đề xuất khả thi. Bổ sung hồ sơ trình duyệt có phiên bản nối lô đo và nhóm điều phối. Giữ các item NORMAL, nhiệm vụ Crew, bằng chứng, nghiệm thu và đóng nhóm hiện hành. Chỉ gộp thao tác phê duyệt phương án trước thi công.

1. PM mở Kho lỗi → lô đo → chọn điểm đủ điều kiện → chọn phương án chung, sửa ngoại lệ → kiểm tra và trình. Điểm bị loại hiện rõ. Nếu không thể giao chung, PM xác nhận lại phạm vi trước khi trình.
2. SUP vào Phê duyệt gói → mở đúng một phiên bản → xem từng nguồn, phạm vi, số đo, ảnh, phương án và bảng kiểm → duyệt cả lô hoặc trả lại. Không nhập mã kỹ thuật, không tự chọn lại nguồn.
3. PM mở lại đúng hồ sơ ở máy khác → thấy sẵn sàng 3/3 → chọn một Crew, hạn, hướng dẫn → giao đúng nhóm. Không chờ đề xuất gom, không chọn lại điểm, không tự giao ngay khi duyệt.
4. Crew nhận 3 nhiệm vụ NORMAL riêng. Nộp, bổ sung và nghiệm thu từng điểm. Giữ quyền PM/SUP sau thi công. B phát sinh không tự gia nhập lô đã duyệt.

## 2. Đối chiếu source và lô B4399AE8

**CURRENT_VERIFIED ở source local** · Đường dẫn repository bên dưới tương đối từ `RoadGuardSystem.Repositories/Implementations/Repairs/`.

| Thành phần hiện có | Hành vi và phần cần bổ sung |
|---|---|
| `RepairWorkflowRepository.Producing.cs`, ProposeItemAsync / ApproveItemAsync | PM đề xuất và SUP duyệt từng item, có hash phương án và lịch sử. Tách phần xử lý trong giao dịch để dùng lại. Không gọi N endpoint từ Web |
| `NormalDispatchRepository.cs`, ContextAsync | SUP tạo context cho item NORMAL ReadyToAssign, kiểm người duyệt, hash, phiên bản, reservation, reason, roadPart và methodCode. Nguồn FIELD phải READY, khớp hash và có CONFIRM đúng submission. R2 có nguồn POINT_MEASUREMENT riêng |
| `NormalDispatchRepository.cs`, Candidates / CandidatesAsync | Đọc Defect và item còn hiệu lực. `Grouping.IsConfirmed` lấy từ `defect.Status == DefectStatus.Verified`. Context thiếu hoặc cũ làm các trường phương pháp, phần đường và lý trình trống. Nhiều scope trên một lỗi cần chọn rõ |
| `RoadGuardSystem.BusinessObjects/Repairs/RepairGrouping.cs` | MissingReason kiểm trạng thái Defect trước khi xét phần đường/phương pháp. Suggest phân vùng theo dự án, đường, tuyến, LocationVersion, phần đường và phương pháp. Kiểm biên 100 m trên cả nhóm |
| `NormalDispatchRepository.Groups.cs`, CreateAsync | Hiện chỉ PM tạo nhóm 2–100 thành viên. Kiểm itemVersion, context, trùng Defect, xung đột và một nhóm tương thích bao phủ toàn bộ lựa chọn. Không thể gọi công khai endpoint PM dưới phiên SUP |
| `NormalDispatchRepository.Dispatch.cs` | PM gửi đầy đủ members và assignment từng item. Có intent/step, kiểm nhóm, gọi AssignInTransactionAsync, trả COMMITTED và đọc progress. Bổ sung cách dựng members từ hồ sơ đã duyệt ở BE |
| `NormalDispatchRepository.Groups.cs`, View / CloseAsync | Crew chỉ xem thành viên được giao. PM đóng nhóm hoàn thành khi mọi thành viên được xác nhận. Giữ riêng đóng hủy theo quyền, không coi hủy là nghiệm thu |
| `RoadGuardSystem.API/Controllers/NormalDispatchController.cs` | Giữ candidates, grouping-contexts, groups, detail, dispatches, progress và closure. Không sửa payload cũ để ép theo lô |

**Bằng chứng FE báo, chưa xác minh trên DB thật.** Lô đo `b4399ae8-adf0-46fe-8fa1-7c718f8cd2d7` có 3/3 đo đã CONFIRM, 3/3 item được duyệt, 0/3 đã giao, context trống và SOURCE_NOT_CONFIRMED. Đây là các điều kiện khác nhau. Theo code local, chỉ thiếu context chưa đủ giải thích mã lỗi. Phải kiểm thêm trạng thái Defect, version BE thực tế và liên kết nguồn. Không đặt Verified bằng script hoặc bắt Crew đo lại chỉ dựa trên mã đó.

- Lý trình có thể lấy từ `locationProof.observedChainageMeters` khi observedRouteVersionId khớp và khung tọa độ hợp lệ. Chưa biết ba giá trị thực nên chưa thể kết luận có nằm trong 100 m.
- Chưa chứng minh được roadPart và methodCode đã lưu trong phương án được duyệt. Không chỉ định MAIN/PATCH hay 0 m thay dữ liệu thiếu. Không tách mã bằng cách đoán từ mô tả.
- Cần báo từng điểm với defectStatus, task/submission/decision, hash và nguồn hiện hành, obligation, package, item, approvedPlanHash, context mới nhất, phiên bản tuyến, lý trình, reservation, nhóm/intent/task đang tồn tại. Chỉ dùng dữ liệu được cấp quyền. Đối soát trước, ghi khôi phục sau khi được phép riêng.

## 3. M0 · Các quyết định kỹ thuật đề xuất

### 3.1. Định danh và nguồn

- `defectGroupId` là nhóm nguồn có thể đổi. `measurementBatchId` là lô đo. `lotId + revision` là hồ sơ trình. `normalDispatchGroupId` mới là nhóm giao. `intentId` là lần giao. `taskId` là từng nhiệm vụ thi công, khác `fieldTaskId` đo. Không thay lẫn.
- Thành viên tham chiếu project, measurementBatchItem, fieldTask, defect, obligation, package, item, nguồn typed và phiên bản. Kiểm liên kết hai chiều. Không ghép theo vị trí mảng, tên, GPS hoặc một mình defectId.
- FIELD giữ submissionId + contentHash, READY, CONFIRM còn hiệu lực khớp task/project, nguồn và phiên bản tuyến. POINT_MEASUREMENT dùng referral ACCEPTED + version + hash qua AcceptedPointMeasurementSource.ReadAsync, đúng Defect và scope, đúng quan hệ điểm với task đo. Không dùng assessmentId làm submissionId, không giả FIELD Completed. Chỉ đưa nguồn R2 vào lô khi chứng minh được quan hệ lô đo.
- Có một nguồn hợp lệ thì chọn. Nhiều nguồn thì ưu tiên quan hệ hiện hành có căn cứ rõ. Nếu vẫn mơ hồ trả danh sách đã lọc quyền với thời gian, số đo và ảnh cho PM chọn. Tái kiểm khi trình và duyệt. Không lấy bản mới nhất chỉ theo thời gian.
- Cùng Defect có nhiều nghĩa vụ thì yêu cầu PM chọn đúng nghĩa vụ và item. Không đưa hai phạm vi cùng Defect vào một nhóm trái guard cũ. Không tự tạo thêm nghĩa vụ nếu đã có hồ sơ tương ứng nhưng chưa ghép được.

### 3.2. Danh mục và điều kiện chia

Tại M0 rà nguồn danh mục trong hệ thống và tài liệu nghiệp vụ. Hiện thấy kiểm mã kỹ thuật và cột lưu mã trong `NormalDispatchGroupConfiguration.cs`, chưa có bằng chứng đủ về bộ mã tiếng Việt chuẩn. Nếu chưa có nguồn chính thức, đề xuất danh mục có code ổn định, labelVi, version, thời hạn, phạm vi áp dụng, liên kết method với loại lỗi, phần đường và checklist. Ghi kèm version và nhãn khi trình. Cần phê chuẩn bộ giá trị ban đầu trước khi mở ghi thật. Thiếu cấu hình trả lỗi rõ, không seed ví dụ thành nghiệp vụ.

Tự điền phần đường chỉ khi đối chiếu duy nhất từ dữ liệu tuyến hiện hành. PM chọn theo tên nếu thiếu. Phương án chung có thể ghi đè từng điểm nhưng không cho giao chung nếu khác khóa gom. Kiểm 2–100 điểm khác Defect, cùng project, physicalRoadId, routeVersionId, LocationVersion, roadPart, methodCode, không khẩn cấp, không chồng giữ chỗ, không có binding đang thực hiện. Lý trình hợp lệ theo code hiện có, không làm tròn để lọt biên.

`max(chainage) - min(chainage) <= 100 m`. Ví dụ 100, 150, 200 hợp lệ về khoảng cách. 100, 180, 260 trải 160 m nên chỉ gợi ý 100+180 và xử lý riêng 260 nếu không có nhóm phù hợp. Không tự tách. Một điểm dùng giao lẻ. Trên 100 điểm đề xuất chia trước khi trình. Không đồng nhất giới hạn danh sách ứng viên với số thành viên một nhóm.

### 3.3. Vòng đời và quyền

`PENDING_APPROVAL → REVISION_REQUIRED → PENDING_APPROVAL (revision mới)` hoặc `PENDING_APPROVAL → READY_TO_DISPATCH → DISPATCHED → IN_PROGRESS → COMPLETED`. Hồ sơ cũ thiếu chứng cứ hiển thị NEEDS_RECONCILIATION. Giữ trạng thái native từng item và nhóm. READY_TO_DISPATCH chỉ khi nhóm đúng phiên bản có đủ mọi context và không có blocker. Khi dữ liệu thay đổi, trả canDispatch=false và lý do, không tự sửa snapshot. COMPLETED dùng kết quả hoàn tất hợp lệ và trạng thái đóng nhóm tương ứng, không dựa vào số đã nộp.

PM sở hữu lựa chọn thành viên lúc trình. SUP chỉ duyệt dữ liệu đã trình. BE tạo nhóm như hệ quả của quyết định SUP trên lựa chọn PM đã ký nhận. Không giả actor PM, không mở endpoint tạo nhóm PM cho SUP. Lưu submittedBy, approvedBy và audit tạo nhóm do duyệt lô riêng. Trước khi code phải xác minh bất biến actor/trigger nhóm, bổ sung provenance nếu cần. Không cho Web tự gọi từng item.

## 4. Contract đề xuất cho Web

**Chưa được gọi trên Ubuntu.** `P=/api/v1/projects/{projectId}`, `L=P/normal-repair-lots/{lotId}`, `G=P/normal-dispatch-groups/{groupId}`. Giữ cơ chế cookie, CSRF, private/no-store, giới hạn quyền đọc ảnh và project membership. Mọi lệnh ghi có Idempotency-Key. Dùng If-Match mạnh cho tài nguyên có version.

| API đề xuất | Quyền | Hành vi |
|---|---|---|
| GET P/normal-repair-options | PM/SUP | Danh mục hiệu lực, label, code, version và quy tắc |
| POST P/normal-repair-lots/preview | PM | Nhận measurementBatchId, version nguồn, lựa chọn và phương án. Trả eligibility, nguồn, blockers và suggestedPartitions. Không ghi hoặc giữ chỗ |
| POST P/normal-repair-lots | PM | Chốt lựa chọn tường minh và tạo revision 1. Kiểm lại version nguồn, liên kết hoặc tạo hồ sơ native cần thiết, trả 201 + ETag |
| GET P/normal-repair-lots | PM/SUP | Lọc measurementBatchId, state, phân trang và tóm tắt. Một dòng mỗi lô, tránh lặp dòng item trong hàng chờ mới |
| GET L | PM/SUP | Chi tiết snapshot, nguồn và bằng chứng theo quyền, người trình/duyệt, memberCount, approvedCount, assignedCount, submittedCount, confirmedCount, blockingReasons, allowedActions, normalDispatchGroupId, latestDispatch và ETag |
| POST L/request-revision | SUP | reason và affectedMemberIds thuộc revision. Trả toàn lô, không duyệt phần còn lại |
| POST L/revisions | PM | Sau trả lại, If-Match hiện hành và payload đầy đủ. Tạo revision kế tiếp, giữ bản cũ để xem và ngăn duyệt nhầm |
| POST L/approve | SUP | Body chỉ reason, dùng ETag lô. Tạo quyết định, context và một nhóm trong một giao dịch. Không tạo nhiệm vụ |
| POST L/dispatches | PM | Crew, hạn và chỉ dẫn. Dựng assignment riêng theo thành viên. Không cho truyền danh sách mới |
| GET G/dispatches/{intentId} | Theo quyền progress hiện hành | Tận dụng API cũ. GET L phải cho biết biên nhận gần nhất ngay cả khi Web chưa nhận intentId. Nếu role không có quyền progress gốc, trả tóm tắt theo quyền qua GET L |

Ví dụ body trình rút gọn cho một thành viên trong mảng 2–100. Các tên trường cần chốt OpenAPI M0.

```json
{
  "measurementBatchId":"<batch>","measurementBatchVersion":"<version>",
  "name":"Lô tuyến Kênh Đông",
  "defaults":{"roadPart":"<catalog-code>","methodCode":"<catalog-code>","repairPlan":"<phương án>","checklistVersion":"<version>"},
  "members":[{
    "measurementBatchItemId":"<batch-item>","fieldTaskId":"<task-đo>","defectId":"<defect>",
    "source":{"kind":"FIELD_SUBMISSION","submissionId":"<submission>","contentHash":"<hash>"},
    "packageId":"<package>","itemId":"<item>","itemVersion":"<version>","obligationId":"<obligation>",
    "overrides":{}
  }]
}
```

Ví dụ duyệt `{"reason":"Đã kiểm tra phương án và căn cứ của cả ba điểm"}`. Thành công trả lotId, revision, state READY_TO_DISPATCH, normalDispatchGroupId, approvedCount=memberCount, blockingReasons rỗng và ETag mới. Nếu SUP yêu cầu chỉnh một điểm, PM trình revision mới cho toàn bộ phạm vi còn lại.

Ví dụ giao `{"crewId":"<user-id>","dueAt":"<utc-tương-lai>","instructions":"Thi công theo hồ sơ đã duyệt"}`. Trả intentId, groupId, state COMMITTED và URL progress. Khi timeout, đọc GET L rồi kiểm intent và kết quả từng thành viên. Nếu chưa rõ kết quả thì retry đúng key/body/If-Match gốc, không tạo lệnh mới. Không hiển thị đã giao khi mới có request hoặc pending.

## 5. Ghi nguyên tử, chống trùng và thay đổi dữ liệu

1. **Schema bổ sung.** Đề xuất NormalRepairLot, bản revision và member snapshot bất biến, quyết định theo revision, liên kết nhóm/intent, liên kết audit khôi phục. Dùng FK project và ID thực, rowversion, unique(lotId,revision), unique(revisionId,itemId), một quyết định cuối mỗi revision, một nhóm hiện hành mỗi revision, chặn giữ chỗ trùng item ở cả luồng lẻ và lô. Không tạo hai bảng task. Không thay migration đã áp dụng.
2. **Trình.** Khóa theo thứ tự project → lot → package/item theo ID → scope/nguồn theo convention native. Đọc lại quyền, version, nguồn, danh mục, phạm vi. Lưu snapshot đã hợp nhất defaults và overrides, hash nội dung và version từng nguồn. Kiểm writer lẻ để không thể duyệt/giao riêng item đang thuộc hồ sơ chờ. Khi trả lại, giải phóng giữ chỗ đúng revision theo policy, không xóa lịch sử.
3. **Duyệt.** Một receipt ngoài cùng và transaction serializable. Kiểm ETag aggregate và version từng item, đúng revision, quyền SUP, nguồn, plan hash, khoảng cách và conflict. Dùng chung logic ApproveItemAsync, ContextAsync, CreateAsync sau khi tách phần lõi chạy trong transaction. Dùng version sau khi approve, không dùng lại ETag trước ghi. Xử lý nhiều item cùng package không gây stale do chính transaction. Lưu context và group, kiểm đếm N/N/1 trước commit. Nếu lỗi giữa chừng rollback cả quyết định, event, reservation, context, group và receipt thành công.
4. **Giao.** Tải lại group, item, binding, quyền PM, Crew hoạt động đúng dự án, dueAt, scope và conflict. BE sinh NormalGroupDispatchInput trọn vẹn từ snapshot. Mỗi task lấy đúng route, segment, vị trí, sourceKind, measurement type, measurementScope, plan và checklist của điểm đó. Lưu instructions có đường đọc lại trên Mobile. Gọi chung logic DispatchAsync và AssignInTransactionAsync trong một transaction. Không mở lồng hai receipt công khai, không gọi HTTP nội bộ. Thông báo qua outbox chỉ có hiệu lực sau commit. Không giao dở.
5. **Đua và replay.** Phạm vi key gồm actor, project, operation và hash ý định gắn lot/revision. Cùng key đúng nội dung trả receipt sau kiểm quyền, kể cả khi version đã tăng do chính lệnh đó. Khác nội dung trả 409. Khác key vẫn khóa và ràng buộc duy nhất tại DB. Không retry bằng cách tự thay actor hoặc dữ liệu. Đọc lại quyền trên replay.
6. **Tiến độ.** Theo từng member và binding đúng lần thực hiện. Tách approved, assigned, submitted, confirmed và returned. Không tính trùng lần nộp bổ sung. Nếu quyết định mất hiệu lực, tính lại và chặn đóng sớm. Crew chỉ thấy các thành viên được giao. Không dùng số đã nộp thay số final.

Lỗi dùng ProblemDetails kèm code, correlationId, memberId/itemId phù hợp quyền, role cần xử lý và retryable. Phân biệt DEFECT_NOT_VERIFIED, MEASUREMENT_NOT_CONFIRMED, GROUPING_CONTEXT_MISSING, METHOD_OR_ROAD_PART_MISSING, CHAINAGE_UNAVAILABLE, GROUP_SPAN_EXCEEDED, ITEM_ALREADY_ASSIGNED, APPROVED_SCOPE_CHANGED và nguồn mơ hồ. Khi context chưa tồn tại ở preview trước duyệt, đó là dữ liệu sẽ được tạo, không chặn nếu đủ căn cứ. Không phá mã legacy của candidates. Dùng 403 sai quyền, 428 thiếu precondition. Với contract mới đề xuất 412 khi If-Match sai, 409 khi xung đột nghiệp vụ. API nhóm hiện tại vẫn có 409 concurrency_conflict.

## 6. Lô cũ và thứ tự thực hiện

- **M0 — Đối soát chỉ đọc.** Dựng fixture tương đương lô mẫu trên SQL cô lập. Lập báo cáo tách Defect chưa Verified, đo chưa CONFIRM, thiếu context và thiếu mã. Kiểm nguồn danh mục, quyền tạo group khi SUP duyệt, đọc lại pin R2 trên client, giới hạn lô đo gốc và khả năng tạo fixture 100 điểm đúng workflow. Đóng băng DTO, lỗi và OpenAPI trước khi nối Web.
- **M1 — Readers và preview.** Dùng truy vấn theo tập, không N+1. Kiểm 2–100, toàn khoảng 100 m, nhiều nghĩa vụ, các phiên bản và quyền. Preview không thay đổi số bản ghi.
- **M2 — Trình, trả và trình lại.** Migration additive, readback ETag, snapshot và audit. Khóa đường ghi lẻ xung đột, giữ tương thích item không thuộc lô. Kiểm nâng cấp DB đã có dữ liệu, rollback khi rỗng và guard downgrade khi có lịch sử.
- **M3 — Duyệt nguyên tử.** Một lệnh SUP, đủ N quyết định + N context + một nhóm, chưa tạo task. Thử lỗi thành viên thứ hai và race hai SUP.
- **M4 — Giao và đối soát.** Một lệnh PM, N task, một intent, readback sau timeout, progress và closure cũ. Đo thời gian thực tế cho 3 và 100 điểm, số truy vấn, thời gian giữ khóa và timeout. Nếu không phù hợp đồng bộ, thiết kế trạng thái PROCESSING có phục hồi trước khi chuyển sang async. Không kéo timeout để che lỗi.
- **M5 — Hồ sơ cũ.** Trước tiên chỉ dry-run. Nếu có nhóm đúng hoàn toàn thì đề xuất liên kết. Nếu đã giao thì trả về nhiệm vụ hiện có. Nếu giao một phần hoặc khác phạm vi thì chặn và đối soát thủ công. Chỉ phục hồi từ bằng chứng đã duyệt, có audit riêng và cho phép ghi riêng. Thiếu ánh xạ nhưng chứng minh nội dung không đổi cần quy định được duyệt. Thiếu dữ liệu kỹ thuật thật thì PM bổ sung và SUP xét một revision mới. Không xóa phê duyệt cũ, không tự giao. Chạy lại không phát sinh trùng.
- **M6 — Phát hành có kiểm soát.** SQL cô lập và HTTP theo role, schema inventory, source excerpts, contract, discovery/manifest và TRX. Handoff Web/Mobile và ví dụ timeout. Đề xuất cờ riêng mặc định tắt. Tắt tạo mới vẫn bảo toàn đọc lịch sử và xử lý lô đang thực hiện. Không rollout hoặc ghi production từ kế hoạch này.

## 7. Điều kiện nghiệm thu theo FE

| ID | Kiểm chứng cần lưu |
|---|---|
| N01 | 3 điểm hợp lệ, một lần trình, một dòng chờ SUP, đúng ba liên kết |
| N02 | Một lần duyệt, DB có 3 quyết định + 3 context + 1 nhóm và 0 task thi công |
| N03 | PM mở trên máy khác, trạng thái và nút giao lấy từ GET L, không ghép lại |
| N04 | 1 COMMITTED, 3 task cùng Crew, tọa độ/phạm vi riêng, kiểm readback Mobile |
| N05 | 100 điểm hợp lệ, một lệnh mỗi bước, đo thời gian và SQL, kiểm đủ 100 nhiệm vụ |
| N06 | 1, 2, 100, 101 thành viên, biên 100 m, 100,001 m, chuỗi 100/180/260 m |
| N07 | Sai hash/nguồn/frame, thiếu lý trình, nhiều nguồn/nghĩa vụ, sai Defect và referral bị thay |
| N08 | Gây lỗi điểm 2 lúc duyệt và giao, xác nhận rollback toàn bộ và không phát thông báo |
| N09 | Hai PM, hai SUP, hai key, replay cùng key, mất mạng trước/sau commit, không tạo trùng |
| N10 | Đảo vai trò, sai dự án, đổi membership, sai CSRF và Crew ngoài nhóm không đọc/ghi được |
| N11 | Trả một điểm, trình lại, duyệt revision cũ bị từ chối. Đổi nhóm lỗi gốc không sửa snapshot |
| N12 | Fixture B4399AE8, so sánh dry-run và chạy lại khôi phục, giữ quyết định có chứng cứ |
| N13 | 2/3 đã nộp, một điểm cần bổ sung, không mất hai kết quả, không đóng sớm |
| N14 | Regression NORMAL lẻ, group cũ, FIELD, FastTrack R2, offline V1–V4 và lỗi B độc lập |

**Kết luận cho FE.** Có thể giữ màn cũ và luồng nhiệm vụ NORMAL cũ. Web cần bổ sung hồ sơ tổng và trạng thái theo quyền. Mobile cần kiểm đọc được chỉ dẫn và vị trí từng nhiệm vụ, chưa có lý do đổi payload nộp chỉ để duyệt lô. Các route normal-repair-lots vẫn là đề xuất. Lô thật chưa được xác minh hoặc sửa.



## 8. Kết quả triển khai và tự review

Đã triển khai M0–M6 trong source local. Migration additive `20261221133422_NormalRepairLots` thêm lot revision/member snapshot, rowversion, FK/index/check constraint và guard downgrade 53444. Luồng preview, submit, request-revision, revise, approve, dispatch và reconciliation dùng cookie/CSRF, quyền PM/SUP, ETag, idempotency receipt, serializable transaction, audit và các core native hiện có. SUP approval tạo item/context/group trong cùng transaction. Dispatch tạo task NORMAL riêng từng member và trả intent COMMITTED. Existing FIELD và POINT_MEASUREMENT được recheck bằng hash/version/frame/scope.

Đã bổ sung:
- HTTP test host `FieldPolicyPointHttpTests.NormalLots.cs` với 3 và 100 điểm.
- 3 điểm kiểm quyền, thiếu CSRF, preview blockers, return/revise, stale ETag, concurrent approval/dispatch, replay, timeout/readback, lỗi giữa transaction, rollback không tạo outbox, task instruction, SUPPLEMENT_REQUIRED và migration downgrade guard.
- OpenAPI/manual contract SWG-271..280, source evidence và lane manifest. Handoff Web/Mobile, Postman và `.http` ở `deploy/fe-handoff`.

Kết quả kiểm thực tế:
- `NormalLotRoundTrip` 3 điểm: PASS.
- `NormalLotRoundTrip` 100 điểm: PASS, 1m50s gồm fixture và HTTP.
- enhanced 3-point HTTP: PASS.
- schema inventory/migration: 7 PASS.
- ManualSwaggerContractTests: 44 PASS.
- NormalDispatchSqlTests + FieldDiscoveryFastTrackSqlTests: 6 PASS.
- RepairGrouping + offline protocol unit tests: 28 PASS.
- Regression API cũ: 34 PASS, 5 FAIL tại `CloseoutNormalJourneyHttpTests` do `export_not_ready` ở bước tải PDF export, sau khi luồng review đã hoàn tất. Đây là lỗi regression hiện hữu ngoài phạm vi lot, chưa sửa hoặc hạ assertion.

Hai lượt self-review:
1. Kiểm transaction/reservation và actor provenance. Không còn endpoint công khai để SUP giả PM, item chỉ materialize khi SUP approve, lỗi giữa điểm 2 rollback cả lot/group/context/task/outbox.
2. Kiểm contract/version và compatibility. Legacy group/dispatch, FastTrack R2, FIELD, offline V1–V4 giữ đường cũ. Chưa xác minh remote CI, Ubuntu, MinIO production hoặc dữ liệu lô thật. Feature vẫn cần catalog hiệu lực và cờ `NormalRepairLotsEnabled` ở môi trường triển khai.

Quyết định tự chốt: giữ trạng thái SUPPLEMENT_REQUIRED và các số đếm theo task native, không tự đóng nhóm khi còn điểm bổ sung; dùng `measurementBatchItemId` cho `affectedMemberIds`; không seed danh mục nghiệp vụ mặc định.
