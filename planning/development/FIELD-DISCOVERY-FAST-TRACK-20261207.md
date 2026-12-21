# Lỗi phát sinh khi Crew đang đo hoặc sửa

**Ngày** 07/12/2026  
**Trạng thái** Luồng đã được chủ dự án chốt. BE và migration đã qua kiểm thử local. Contract tích hợp FE nằm trong tài liệu bàn giao.  
**Nhánh** `anh` trong checkout sạch, đã fast-forward lên `origin/develop` tại `34e8d90382a1a318ebd6655c5f21c76ddbc89676`.  
**Phạm vi** BE, SQL, minh chứng riêng tư, thông báo PM và tài liệu tích hợp FE. Chủ dự án đã giao Anh phụ trách riêng gói này trên nhánh `anh`, gồm EF model, migration/snapshot, DI và contract dùng chung. Tích hợp theo thứ tự domain, persistence, HTTP, kiểm thử, rồi bàn giao. Huy tiếp tục phụ trách các gói được giao của mình.

## 1. Quy tắc đã chốt

- Crew đang thực hiện nhiệm vụ đo hoặc sửa dùng chung thao tác **Ghi nhận lỗi mới**. Hồ sơ hiện trường lưu liên kết nhiệm vụ gốc và assignment đã giao, Crew, ảnh trước, mô tả, loại lỗi dự kiến, thời điểm, vị trí và số đo có đơn vị. Crew được báo thiếu GPS hoặc số đo và chuyển PM.
- PM có thể cấp trước quyền xử lý phát sinh cho Crew trong một chuyến, giới hạn theo dự án, Crew đang được giao, đoạn tuyến, loại lỗi và thời hạn. BE kiểm tra policy đã phát hành, vị trí, coverage bàn giao/bảo hành hoặc bảo trì, số đo, checklist, điều kiện dừng và xung đột trước khi cho sửa. Crew vẫn phải thực hiện bước bắt đầu sửa.
- Đủ điều kiện thì mở hồ sơ Fast Track độc lập trong cùng chuyến. Crew chụp ảnh sau sửa, nộp kết quả và chờ PM xác nhận theo luồng Fast Track hiện có. Supervisor nhận thông tin theo luồng hiện có.
- Chưa đủ điều kiện thì giữ hồ sơ và báo PM kèm nguyên nhân. PM có thể yêu cầu bổ sung, liên kết với khiếm khuyết hiện hữu, ghi nhận khiếm khuyết mới rồi chọn luồng xử lý, hoặc kết luận không phải lỗi kèm lý do.
- Khi mất mạng Crew giữ nháp và ảnh trên thiết bị. Quyết định cho phép sửa lỗi mới cần được BE xác nhận trực tuyến. Quyền offline đang có của các nhiệm vụ Fast Track được giao theo luồng cũ tiếp tục theo R08–R09.

## 2. Đối chiếu source

| Điểm kiểm | Kết quả trên develop | Thay đổi cần có |
| --- | --- | --- |
| Nguồn phát hiện | `CandidateDecisionService` và `CandidateMatchingService` trả `409 source_not_ready` cho `FIELD_OBSERVATION`. SQL `SourceDecisions` và `DefectSourceLinks` chỉ có quan hệ kiểu Report/AI. | Hồ sơ phát sinh cần producer và quan hệ nguồn có thật. Dùng luồng quyết định riêng cho đợt đầu, giữ các API xác nhận Report/AI. |
| Nguồn nhiệm vụ | `FieldInspectionTask.CreateOperational`, `ValidateSourceAsync`, `CK_FieldInspectionTasks_Source` và `TR_FieldInspectionTasks_H3Scope` chỉ có nguồn `REPORTER` và `SURVEY`. | Bổ sung nhánh nguồn FIELD_OBSERVATION với quan hệ SQL đến hồ sơ đã ghi nhận và đúng Defect. Tuyệt đối giữ nguyên kiểm tra hai nguồn cũ. |
| Tạo và bắt đầu Fast Track | `CreatePackageAsync`, `ProposeItemAsync` và `AssignItemAsync` yêu cầu PM. `StartExecutionAsync` yêu cầu binding, first-start và assessment đúng task, đúng Crew. | Dùng PM grant làm căn cứ cấp hạng mục mới, lưu cả PM cấp và Crew thao tác. Tách phần nghiệp vụ dùng trong cùng giao dịch từ producer hiện có. Tận dụng kiểm tra Fast Track tại lúc bắt đầu. |
| Phạm vi và ảnh | Ảnh `BEFORE` hiện có gắn theo task. `RequestedScopeAsync` yêu cầu phạm vi vật lý và pin phiên bản tuyến. Kiểm tra formal scope đang dựa trên các obligation của Defect tương ứng. | Dùng ảnh gắn vào đúng hồ sơ phát sinh. Kiểm cả khả năng là lỗi/nhiệm vụ đã có trong cùng vùng vật lý, kể cả Defect khác. GPS của ảnh chỉ là một nguồn bằng chứng. |
| Thông báo | H6 dùng nguồn đã xác thực và kiểm lại phạm vi khi đọc. Các loại thông báo hiện tại chưa có producer dành cho hồ sơ này. | Thêm sự kiện nội bộ khi chờ PM, khóa chống gửi trùng, scope mở đúng hồ sơ. Giữ `metadata` và quy tắc đọc theo dự án hiện hành. |

**Nguồn kiểm** `FieldInspectionWorkflowRepository.Business.cs`, `FieldInspectionTaskConfiguration.cs`, `20261008171739_BaselineCurrentSchema.cs`, `RepairWorkflowRepository.Producing.cs`, `RepairWorkflowRepository.Execution.cs`, `RepairFtEligibility.cs`, `UploadService.cs`, `HUY-FINAL-INTEGRATION.md` R03–R20.

## 3. Mô hình và contract

Tất cả đường dẫn dưới đây nằm dưới `/api/v1/projects/{projectId}`. Xem tài liệu bàn giao để lấy yêu cầu body, lỗi và các bước dùng route. WebSession kèm CSRF theo cơ chế hiện có cho mutation. Mobile dùng phiên đăng nhập hiện có. Mutation dùng `Idempotency-Key`, cập nhật trạng thái dùng `If-Match`; GET chi tiết và mutation trả ETag theo quy ước BE.

| Route | Chủ thể | Hành vi |
| --- | --- | --- |
| `POST /field-inspection-tasks/{taskId}/observation-grants` | PM hiện hành | Chỉ định quyền trên assignment hiện hành, pin phiên bản policy/đoạn tuyến, loại lỗi, giới hạn thời gian, mẫu phương án sửa và checklist. |
| `POST /field-inspection-tasks/{taskId}/observation-grants/{grantId}/revoke` | PM hiện hành | Thu hồi với lý do. Khóa với thao tác bắt đầu sửa. |
| `POST /field-inspection-tasks/{taskId}/observations` | Crew đang được giao | Tạo hồ sơ nháp với `clientObservationId` duy nhất, trả `observationId` và version. Scope upload ảnh dùng chính hồ sơ này, cùng cơ chế multipart và xác minh hiện tại. |
| `POST /field-observations/{observationId}/submissions` | Crew đang được giao | Nộp nội dung, số đo, checklist, vị trí và danh sách ảnh đã VERIFIED. Trả `PENDING_PM` và `reasonCodes`, hoặc `FAST_TRACK_READY` và các ID nhiệm vụ/hạng mục sửa. |
| `GET /field-observations`, `GET /field-observations/{observationId}` | PM hiện hành, Crew đọc hồ sơ thuộc phạm vi của mình | Danh sách phân trang và chi tiết có nguồn, bằng chứng, tọa độ/tình trạng vị trí, số đo, trạng thái, version, quan hệ đến nhiệm vụ gốc và hồ sơ xử lý. GET ảnh có route scope riêng hoặc dùng generic file sau khi đã kiểm cùng phạm vi. |
| `POST /field-observations/{observationId}/decisions` | PM hiện hành | `REQUEST_SUPPLEMENT`, `KEEP_NEW`, `LINK_EXISTING`, `REJECT` với lý do. KEEP_NEW và LINK_EXISTING ghi quan hệ nguồn đích, dùng Defect hiện có cho các bước sau. |

Hồ sơ lưu thời điểm Crew khai báo tách khỏi thời điểm server nhận. GPS chụp tách khỏi vị trí trên tuyến đã xác minh. Giữ bản nộp và quyết định cũ, bổ sung bằng bản nộp mới. Không có quyết định mặc định khi quyền hết hạn.

### Quyền theo chuyến

Grant gắn với `projectId`, `parentTaskId`, `parentAssignmentId`, `crewUserId`, `grantedByUserId`, `policyRevisionId`, `defectTypeCode`, phạm vi vật lý/pins, mẫu phương án, checklist và khoảng thời gian. Phiên bản đã cấp bất biến, thu hồi ghi riêng. Cấp quyền phải được audit. Hạng mục Fast Track mới phát sinh gắn với grant và hồ sơ gốc, thời hạn còn lại không kéo dài do mở nhiệm vụ con. Chuyển Crew trên nhiệm vụ gốc làm grant cũ mất hiệu lực đối với lần bắt đầu sửa mới.

### Điều kiện mở và thi công

- Chỉ dùng đoạn tuyến đã được xác định theo phiên bản/pins do BE kiểm. Nếu không thể đối chiếu vị trí với phạm vi được PM cho phép hoặc nghi có xử lý trùng, đưa về PM. Không đặt bán kính GPS mới cho luồng này.
- Yêu cầu ảnh trước đã VERIFIED, đúng Crew/dự án/hồ sơ, đủ dữ liệu để kiểm policy và có rõ trạng thái cho từng điều kiện dừng cấu hình. Dữ liệu UNKNOWN giữ nguyên. Nếu có điều kiện dừng thì chuyển PM kể cả khi mọi số đo đạt.
- Kiểm quyền hiện hành, thời hạn/thu hồi, trùng công việc và coverage lúc mở, rồi kiểm lại lúc bắt đầu sửa. Chỉ khi API bắt đầu sửa trả thành công thì FE hiển thị được phép thi công. Luồng mới yêu cầu bắt đầu trực tuyến, gồm cả trường hợp trước đó đã mở hạng mục.
- Thao tác ghi nhận qua origin UUID và nội dung bất biến; gửi lại giữ nguyên kết quả lần đầu, cùng origin với nội dung khác trả `409`. Giao dịch gồm hồ sơ, nguồn, package/item/assignment nếu có, audit, receipt và outbox. Lock theo phạm vi hiện trường, trước khi kiểm xung đột và tạo ca sửa. Thay đổi đồng thời revoke/reassign hoặc quyền phạm vi lấy kết quả theo thứ tự transaction thực.
- Nếu hợp lệ về quyền nộp nhưng không đủ điều kiện tự sửa thì trả trạng thái nghiệp vụ `PENDING_PM`, không dùng lỗi transport thay cho trạng thái này. Credential sai trả `401`; quyền/CSRF sai dùng lỗi hiện có; sai project/hồ sơ dùng scope guard; payload sai trả `400`; tranh chấp version hoặc origin trả `409`; thiếu precondition trả `428`.

## 4. Trình tự thực hiện và tiêu chí nhận

- [x] Nguồn ghi nhận và quyền theo chuyến. Kiểm cấp/thu hồi, giới hạn phạm vi, quyền PM và Crew, TTL, không đổi nhiệm vụ gốc.
- [x] HTTP nộp hồ sơ và ảnh riêng tư. Kiểm hai loại nhiệm vụ gốc, missing GPS, ảnh sai đối tượng, retry cùng origin, bản nộp mới cho bổ sung, PM get/decision và outbox 1 lần.
- [x] Mở ca Fast Track với điều kiện thực. Dùng cùng transaction tạo nguồn -> Defect -> formal obligation -> package/item -> binding/first-start/assessment hợp lệ. Readback ID/version và tiếp tục qua API sửa hiện hành. Test thiếu quyền, không rõ vị trí, ngưỡng, policy, coverage hết hạn, stop, nghi trùng và race. Từ chối mọi chuyển trạng thái bắt đầu offline đối với ca phát sinh.
- [x] Test local theo thứ tự domain, HTTP có cookie/CSRF và Crew token, SQL thật cô lập, minh chứng trước/sau với kho riêng tư, PM xác nhận. Kiểm migration trên DB mới và DB có dữ liệu, đặc biệt dữ liệu Report/AI/FIELD và nhánh Fast Track cũ. Hai lượt self-review theo quy tắc repo.
- [x] Cập nhật Knowledge Space BE và handoff FE theo contract đã kiểm.
- [ ] Fast-forward `origin/anh`, tích hợp và test đúng HEAD `develop`, cập nhật `deploy`, chờ CI của đúng SHA. Dùng updater pin SHA trên Ubuntu với backup HDD, kiểm schema/health và các route theo quyền. Không reset dữ liệu. Kiểm rollback tương thích trước rollout, gồm trường hợp có hồ sơ FIELD_OBSERVATION đã được ghi bằng bản mới.

**Bằng chứng cần có trước phát hành** Test có dữ liệu coverage hợp lệ thật trong DB local cô lập. Source `TEST_ONLY` phải bị chặn thi công. Kiểm trên Ubuntu chỉ dùng hồ sơ/demo đã được duyệt và không kết luận luồng sửa thật nếu dự án mục tiêu thiếu coverage hợp lệ.

## 5. Kết quả local

- Build solution và EF model parity đạt. SQL Server cô lập đã chạy cả tạo schema mới lẫn nâng cấp từ `20261128023637_SurveyWarrantySchedule` có nhiệm vụ và assignment Reporter. Sau khi có hồ sơ mới, downgrade trả lỗi `51137` và giữ dữ liệu.
- `1414/1414` unit test, `15/15` test HTTP và `12/12` test SQL đạt. HTTP kiểm WebSession/CSRF, scope ảnh, retry và các luồng cũ liên quan. Nhánh SQL kiểm Crew đang sửa nộp lỗi phát sinh để PM xử lý, Crew đang đo mở đúng một ca Fast Track mới, làm đến PM xác nhận, và thu hồi quyền làm API bắt đầu trả `409`.
- Rà soát phạm vi đã kiểm quyền dự án và assignment, bằng chứng, dữ liệu thiếu, giao dịch và replay. Rà soát tương thích đã kiểm source cũ, schema, hàng rào SQL khi chạy ứng dụng cũ, và GET sau khi hạng mục mất binding hiện hành. Kiểm thử tương thích dùng câu lệnh theo schema trước, chưa chạy nguyên bản BE cũ. Bộ test mới dùng SQL thật với kho đối tượng mô phỏng.
- Xung đột được xét theo nghĩa vụ sửa chữa hoặc an toàn đang mở trên cùng đường. Phạm vi theo tấm bê tông hoặc chỉ có GPS ảnh được chuyển PM. Mobile giữ nháp local và gọi BE trực tuyến để được phép sửa.

- Kiểm tra lại sau lỗi CI ban đầu đạt 16/16 test API và 34/34 test SQL trên máy local. Các bài kiểm bao gồm danh mục seed cho 208 bảng, truy xuất nguồn trigger, đường dẫn API, và nâng cấp nhiệm vụ Reporter/SURVEY có trước migration. EF model và snapshot khớp.

[Bàn giao FE](../../deploy/fe-handoff/FIELD-DISCOVERY-FAST-TRACK.md)
