# RoadGuard BE — Tự dò phản ánh có thể trùng và hàng chờ PM duyệt

**Trạng thái: ASSIGNED — BE local implementation.** Người dùng đã giao triển khai BE và handoff Web theo plan này. Phần M0 bên dưới ghi lựa chọn triển khai. Migration chỉ được áp trên SQL cô lập. Bản mô tả đề xuất ban đầu được giữ làm căn cứ; kết quả kiểm cuối ghi ở cuối tài liệu.

**Base kiểm tra:** `3b821d80f12c89bb885b794f68340c1f9c4d5daf`, worktree `D:/RG-defect-group-batch`, branch `codex/defect-group-batch`. Lúc bắt đầu worktree sạch, tracking refs local `origin/develop` và `origin/deploy` cùng SHA; không xác nhận tip remote mới trong lượt soạn plan. Chọn base và worktree triển khai lại trước M0. Huy điều phối writer cho DbContext, migration/snapshot, DI, OpenAPI và manifest CI theo AGENTS.md.

## Implementation assignment and M0 decisions

Owner assigned local BE implementation in this conversation. Baseline remains 3b821d80; this spec was the only initial untracked WIP. Work includes durable scan jobs, queue GET and Web handoff. One writer owns this slice and the shared migration/DI/contract changes.

M0 implementation choices use the plan defaults. Scan starts at Case project assignment or addition of evidence, bounded at 20 candidates with the existing radius. One current pair row is updated in place with immutable creation ordering; the Case link history remains the approval audit. Job generations are coalesced with lease tokens and at most five attempts. Job/suggestion data is retained with no purge or backfill. Migration downgrade refuses nonempty queues with guard 53292. Source evidence is the first valid original evidence by Evidence ID, otherwise first valid supplement by Evidence ID. A new actor-scoped cursor belongs to the new endpoint only. The existing link command and image pin guards are retained. These decisions introduce no new credential, public media, physical-time claim or production write.

## 1. Mục tiêu và phạm vi

**TARGET_CONFIRMED — hướng do người dùng giao:** Hệ thống chủ động tìm ảnh/phản ánh có thể cùng sự việc khi đủ điều kiện, đưa sẵn vào hàng chờ, PM mở danh sách rồi chọn/bỏ chọn từng ứng viên trước khi phát lệnh liên kết. Demo phải thấy gợi ý xuất hiện dù PM chưa mở chi tiết hay chọn ảnh để dò.

Chức năng gồm ba bước độc lập:

1. Dò tự động và lưu ứng viên có căn cứ.
2. Đọc hàng chờ và ảnh so sánh trong phạm vi dự án của PM.
3. PM chọn Case đích, đánh dấu các phản ánh cần chuyển, nhập lý do và xác nhận qua API liên kết hiện hành.

Giữ nguyên quy trình tiếp nhận, phân tuyến, xác minh ảnh, bảo mật ảnh, kết luận Case/Defect, công bố cho Reporter và Fast Track. Việc có gợi ý không làm thay đổi Case, trạng thái Reporter hoặc tạo nhiệm vụ sửa chữa. Phạm vi M1–M3 chưa gồm AI nhận diện ảnh, gom xuyên dự án, hàng chờ Supervisor, quét lại toàn bộ dữ liệu cũ hoặc thay đổi app Mobile.

## 2. Bản đồ nguồn và phần tái sử dụng

| Nguồn tại base | CURRENT_VERIFIED từ việc đọc source | Vai trò trong plan |
| --- | --- | --- |
| [ReporterReportRepository.CreateAndSaveAsync](../../RoadGuardSystem.Repositories/Implementations/Reports/ReporterReportRepository.cs) | Report và Case **Unassigned** được tạo cùng liên kết hiện hành. Upload phải VERIFIED với đúng scope/version. | Chưa có project khi vừa nhận phản ánh; đợi phân tuyến hợp lệ. |
| [CaseWorkflowRepository](../../RoadGuardSystem.Repositories/Implementations/Cases/CaseWorkflowRepository.cs) và [CaseWorkflowService](../../RoadGuardSystem.Services/Implementations/Cases/CaseWorkflowService.cs) | Triage gán dự án; lệnh link/split kiểm quyền, version, transaction và lưu lịch sử. | Tìm điểm ghi durable work trong transaction triage; link/split vẫn do workflow này sở hữu. |
| [ReporterLifecycleRepository](../../RoadGuardSystem.Repositories/Implementations/Reports/ReporterLifecycleRepository.cs) | Luồng bổ sung gọi `report.AddSupplement` với evidence. | Sau khi lưu ảnh mới và có scope, lên lịch dò lại qua cùng transaction. |
| [ReportPossibleMatchesController](../../RoadGuardSystem.API/Controllers/ReportPossibleMatchesController.cs), [Service](../../RoadGuardSystem.Services/Implementations/Defects/ReportPossibleMatchesService.cs), [Repository](../../RoadGuardSystem.Repositories/Implementations/Reports/ReportPossibleMatchesRepository.cs) | GET theo Evidence ID, PM đang có quyền; SQL so khoảng cách WGS84 cùng dự án, ảnh VERIFIED có GPS CAPTURE/EXIF; sắp theo khoảng cách, độ chênh thời điểm nhận, Report ID. GET không ghi quan hệ. | Tách phần truy vấn thực tế để dùng chung ở worker; giữ response, giới hạn và cursor của GET hiện hành. |
| [Contract đối chiếu Reporter](../../deploy/fe-handoff/REPORT-POSSIBLE-MATCHES.md) và [Case Report details](../../deploy/fe-handoff/CASE-REPORT-DETAILS.md) | Đọc report thuộc Case và ảnh qua content path có xác thực; có fallback đối chiếu thủ công. | Giữ API và scope ảnh, UI dùng ảnh gốc/bổ sung đúng Evidence ID. |
| [CaseLinkDto](../../RoadGuardSystem.DTOs/Cases/CaseWorkflowDtos.cs), [CasesController](../../RoadGuardSystem.API/Controllers/CasesController.cs), [IncidentCase](../../RoadGuardSystem.BusinessObjects/Cases/IncidentCase.cs) | `POST /api/v1/cases/{targetCaseId}/report-links` nhận nhiều `reportIds` cho một Case đích; có ETag, version từng Case nguồn, idempotency và lịch sử. Domain từ chối Case CONCLUDED/LINKED và khác dự án. | Lệnh duy nhất có quyền ghi liên kết. Dùng lại domain guard khi xác định ứng viên có thể duyệt. |
| [OutboxWorkRepository](../../RoadGuardSystem.Repositories/Implementations/Messaging/OutboxWorkRepository.cs), [H6NotificationWorker](../../RoadGuardSystem.API/Workers/H6NotificationWorker.cs) | Có mẫu durable lease/retry. Query lease generic hiện không lọc loại message; H6 có worker thông báo riêng. | Dùng lại pattern SQL/DI và TimeProvider. Chọn queue việc dò riêng ở M1 để tránh consumer thông báo lấy nhầm message. |
| [HTTP test hiện có](../../tests/RoadGuardSystem.ApiTests/Cases/CaseReportDetailsHttpTests.cs) | Source test bao phủ GPS, khoảng cách, quyền, phân trang, truy vấn không tự link và bước link riêng. | Giữ các assertion cũ; bổ sung kiểm worker/hàng chờ. Chưa chạy test trong lượt soạn. |

Đối chiếu FE tham chiếu: checkout Web Khoa `aac900ab999b0d5fc0522fa580e8b076365b901e`, có `PossibleReportMatches`, `LinkReportsModal`, `reportMatchingService` và lệnh link. Màn mới nên dùng lại phần so ảnh, tick chọn và xác nhận. Trạng thái production của giao diện chưa được nghiệm thu. API `candidate-decisions` xử lý **Report → Defect**, không phải lệnh **Report → cùng Case**.

## 3. Luồng đề xuất

### 3.1 Khi nào dò

- **Điểm kích hoạt chính:** triage/điều phối vừa đặt Case vào dự án. Lấy các Report có liên kết còn hiệu lực của Case. Nếu đã có ảnh VERIFIED với GPS hợp lệ, ghi việc cần dò trong **cùng transaction** với mutation; worker chỉ thấy việc sau commit.
- **Kích hoạt bổ sung:** Report đã thuộc Case của dự án và vừa có ảnh bổ sung hợp lệ. Kiểm exact seam lưu evidence, không kích hoạt từ mỗi lần upload complete cho mọi file. Nếu ở M0 phát hiện có luồng nâng trạng thái ảnh sau khi attach, thêm hook ngay lúc ảnh chuyển đủ điều kiện, cùng transaction với việc cập nhật ảnh.
- Report ở Case Unassigned chưa xuất hiện với PM. Khi gán dự án và khi thêm ảnh theo bất kỳ thứ tự nào, lần chuyển đủ cả hai điều kiện phải tạo đúng một yêu cầu dò hữu hiệu.
- Link/split/đổi scope hoặc evidence hết hiệu lực: đọc queue phải loại kết quả cũ ngay; yêu cầu dò lại hữu hạn cho Report bị ảnh hưởng sau split hoặc thay đổi thật. Không ghi job cho replay không tạo thay đổi. Không tự dò lại chỉ vì PM mở/làm mới trang.

### 3.2 Dò và xếp hạng

- Chọn **evidence nguồn** ổn định, đề xuất ảnh gốc VERIFIED có GPS hợp lệ trước, rồi ảnh bổ sung VERIFIED, chốt tie-break theo thứ tự ghi nhận và Evidence ID. Dùng tọa độ CAPTURE/EXIF của ảnh. GPS nhập tay/ngoài miền/thiếu không được dùng để tạo gợi ý tự động. Nếu không có ảnh đủ điều kiện, không đưa vào hàng chờ; giữ luồng thủ công.
- Tận dụng đường truy vấn WGS84 hiện có, cùng dự án, lấy ảnh hợp lệ gần nhất mỗi Report. Bán kính kế thừa cấu hình `ReportPossibleMatchesOptions.RadiusMeters` (mặc định 100 m). Audit M0 chốt ảnh đại diện và tình huống ảnh phụ ở vị trí khác. Giữ endpoint thủ công để PM tự chọn ảnh khác khi cần. Chênh thời gian là số đo tham khảo/xếp hạng, chưa đặt thêm ngưỡng loại theo giờ hay phân loại bằng AI. Chỉ báo **Có thể cùng sự việc**.
- Loại chính Report nguồn, cặp đã cùng Case, Case không còn link được theo guard hiện tại, và cặp khác dự án. Áp các bộ lọc này **trước hạn mức kết quả** để ứng viên cùng Case không chiếm hết top N. Truy vấn nền dùng hạn mức nhỏ (đề xuất 20 ứng viên mỗi lần dò, budget có cấu hình). Đo query plan/IO trên SQL dữ liệu giả đủ lớn trước khi tăng. Chưa cam kết tìm hết mọi trường hợp khi GPS sai, ảnh chụp lệch hoặc vượt hạn mức.
- Một cặp A↔B chỉ có một đề xuất trong cùng dự án và thế hệ dữ liệu. Lưu cặp Report ID theo thứ tự chuẩn nhất quán và giữ riêng hướng so ảnh nguồn/ứng viên. Mỗi kết quả thuộc một cặp; A gần B, B gần C không suy ra A trùng C. Không tự gom thành cụm.

### 3.3 Hàng chờ và thao tác PM

1. PM chọn dự án → Web tự tải hàng chờ có gợi ý sẵn, phân trang. Có thể mở chi tiết từng cặp để xem ảnh, mô tả, khoảng cách và chênh thời điểm. Chọn Case đích tường minh; UI có thể đặt sẵn ngữ cảnh Case đang mở, PM vẫn phải thấy rõ đích trước xác nhận.
2. Checkbox **mặc định bỏ chọn**. Chọn/bỏ chọn là trạng thái UI; mục bỏ chọn không ghi quyết định BE hay mất khỏi hàng chờ. Đổi dự án/đổi Case đích thì xóa selection và ghim dữ liệu cũ.
3. Chuẩn bị một lệnh cho **một Case đích**. Đọc Case nguồn/đích hiện hành bằng API cũ; giữ Report IDs đầy đủ, source versions và ETag. PM nhập lý do. Chặn cặp đã cùng Case, ứng viên hết hiệu lực hoặc selection qua dự án. UI phải yêu cầu xem lại nếu phiên bản/Case đã đổi so với lúc chọn; không chỉ thay version rồi gửi lại cùng lựa chọn.
4. Lệnh hiện hành chịu trách nhiệm kiểm quyền, version của tất cả Case liên quan, trạng thái linkable và ghi lịch sử trong transaction. Nếu một mục không hợp lệ, cả lệnh lỗi; PM tải lại và chọn lại. Retry mất phản hồi dùng **cùng key và payload**; sửa lựa chọn/lý do sau đối soát dùng key mới.
5. Sau link thành công, refresh hàng chờ và Case; đôi Report đã cùng Case biến mất khỏi pending theo dữ liệu liên kết thật. Không thêm bước ghi “approve” riêng tạo lệch trạng thái giữa queue và Case. Khi split ra lại, dùng phiên bản quan hệ mới và dò lại trong phạm vi cho phép.

**Ví dụ demo:** A và B chụp một ổ gà, C là vết nứt gần đó. Sau khi ba phản ánh có project và ảnh hợp lệ, PM mở hàng chờ và thấy ứng viên trước khi bấm vào bất kỳ ảnh nào. PM chọn B vào Case của A, bỏ chọn C. Chỉ B đổi Case, C và ảnh gốc đều giữ nguyên; lần tải sau không còn gợi ý A↔B.

## 4. Contract đề xuất

### 4.1 Endpoint mới duy nhất cho MVP

**PROPOSED** `GET /api/v1/projects/{projectId}/report-link-suggestions?limit=20&cursor=...`

- Auth đúng convention Web cookie và Bearer. Chỉ PM hiện hành có quyền với dự án (`IProjectScopeGuard` + trạng thái actor). Không trả dữ liệu Reporter/SUP/Crew hoặc PM dự án khác. `Cache-Control: private, no-store`.
- `limit` 1–50, mặc định 20; cursor được bảo vệ và ghim actor, project, limit và phiên bản format; sort `createdAt DESC, suggestionId DESC`. Dùng khóa tạo **bất biến**, không sort theo UpdatedAt khiến mục nhảy trang. Khi có đề xuất mới hoặc vừa duyệt, refresh trang đầu; phân trang live không hứa snapshot qua nhiều lần gọi.
- Wire sketch, field phải chốt M0:

      {
        "items": [{
          "suggestionId": "<guid>",
          "source": { "reportId": "<guid>", "caseId": "<guid>", "evidenceId": "<guid>", "caseVersion": "<base64>", "reportVersion": "<base64>" },
          "candidate": { "reportId": "<guid>", "caseId": "<guid>", "evidenceId": "<guid>", "caseVersion": "<base64>", "reportVersion": "<base64>" },
          "distanceMeters": 11.1,
          "timeDeltaSeconds": 30,
          "radiusMeters": 100,
          "reasonCodes": ["WITHIN_RADIUS"],
          "relationship": "POSSIBLE_SAME_INCIDENT",
          "algorithmVersion": "report-match-v1",
          "createdAt": "<UTC ISO-8601>"
        }],
        "nextCursor": null
      }

- Chỉ trả facts cần so sánh và pin để phát hiện snapshot ổn định; không snapshot mô tả, email, thông tin Reporter, raw GPS, ảnh bytes hoặc signed URL vào queue. Nội dung và ảnh đọc qua API đang có, kiểm quyền lại. Versions chỉ phát ra cho item còn hợp lệ, không làm quyền ghi thay Case hiện hành.
- HTTP 200 + items rỗng hợp lệ; 400 validation lỗi limit/cursor; 401 chưa xác thực; 403 thiếu role/scope theo convention; cursor ghim khác filter/phiên bản trả 400 hoặc 409 theo contract chốt M0. Khi flag tắt, đề xuất route trả `404 feature_disabled` sau xác thực; GET `possible-matches` cũ và lệnh link không bị flag mới chi phối.
- Hàng chờ là ứng viên đang duyệt được, không phải lịch sử quyết định. MVP chưa có `dismiss` bền vững, batch nhiều Case đích, stats riêng, hay endpoint điều khiển worker. Nếu cần đặt nút **Không trùng** lưu qua lần mở sau thì xác định riêng guard, lý do, khi nào bằng chứng mới được mở lại và retention; không đánh đồng với bỏ tick.

### 4.2 Lệnh giữ nguyên

`POST /api/v1/cases/{targetCaseId}/report-links` với `If-Match: "<ETag Case đích>"`, `Idempotency-Key` và CSRF cho Web, body:

      {
        "reportIds": ["<Report B>", "<Report D>"],
        "sourceCaseVersions": { "<Case nguồn B>": "<base64>", "<Case nguồn D>": "<base64>" },
        "reason": "<PM xác nhận sau khi đối chiếu>"
      }

Dùng dữ liệu/version thực mà API cũ yêu cầu, không truyền suggestion ID thay Report/Case ID. Nếu hai Report cùng Case nguồn thì chỉ ghim version một lần. Nếu chọn nhiều Case đích thì UI tách thành lệnh độc lập và báo kết quả từng lệnh, nằm ngoài luồng MVP. Chưa bổ sung contract xác nhận pin evidence riêng: link hiện hành bảo vệ **Case version và liên kết thực**; kiểm nguồn current khi đọc/chuẩn bị dữ liệu so sánh. M0 xác minh mutation ảnh/Report có làm đổi Case version không; nếu cần bắt buộc freeze pin ảnh ngay tại commit thì đây là mở rộng contract cần owner chốt, không quảng cáo bảo đảm đó với endpoint cũ.

## 5. Dữ liệu, đồng thời và vận hành

| Thành phần đề xuất | Dữ liệu và ràng buộc |
| --- | --- |
| `ReportDuplicateScanWork` | Khóa job theo project/report và generation do mutation tăng, token lease duy nhất mỗi lần nhận, AvailableAt, LeaseUntil, Attempt, trạng thái/lastCode. Coalesce yêu cầu khi job còn chờ; mỗi job cũ chỉ được hoàn tất đúng generation. Giới hạn batch và retry; không chạy hai job hiệu dụng cho cùng Report. |
| `ReportDuplicateSuggestions` | ID, project, Report pair chuẩn, hướng source/candidate, Case ID, Evidence ID & version pins hai phía, khoảng cách/thời gian, thuật toán/bán kính, createdAt, terminal state/reason hoặc dấu stale. Unique cho cặp theo project trong cùng thế hệ. M0 chọn unique active-pair + mô hình cập nhật thế hệ và giữ audit cần thiết; không tái hiện 2 dòng A→B/B→A. Index danh sách theo project/status/createdAt/ID và index invalidation từ hai Report IDs. |
| Source of truth | CaseReportLinks hiện hành, Case state/version, Report/evidence hiện hành. Candidate queue là projection; Case history là nơi xác nhận tác động của PM. Cặp bị manual link cũng hợp lệ để rời hàng chờ. |

- Khi ghi job: commit cùng mutation, không gọi dịch vụ mạng/AI/MinIO trong transaction. Khi chạy: lease trong transaction ngắn, thực thi SQL theo scope, ghi/upsert đề xuất có điều kiện + hoàn tất job cùng transaction; kiểm lease nonce/generation trước ghi. Worker cũ mất lease không được ghi đè kết quả mới. Nếu ảnh hoặc Case đổi trong lúc dò, bỏ kết quả cũ rồi xử lý generation mới. Plan test crash sau claim, crash khi upsert, deadlock retry, hai replica và job đến sai thứ tự.
- Đọc hàng chờ: lọc current project/link, Case linkability và pin còn hợp lệ **trước phân trang**, tránh lộ ID ngoài scope hoặc bơm trang rỗng sai. Mark terminal/reconcile nền chỉ hỗ trợ dọn danh sách và báo số liệu; stale phải được chặn ngay cả khi worker đang dừng. So sánh version policy cần tránh loại cả queue do thay đổi metadata vô hại, nhưng không được giữ pin sai cho UI duyệt.
- Retry có backoff và giới hạn đề xuất 5 lần cho lỗi tạm thời. Missing GPS/chưa đủ dữ liệu là kết quả nghiệp vụ, không tạo vòng retry vô hạn; hồ sơ có ảnh mới hoặc scope mới kích hoạt lần tiếp. Job chết giữ mã lỗi an toàn để theo dõi và chạy lại có kiểm soát; không log mô tả, email, tọa độ gốc, ảnh, token hoặc key. Bắt metrics độ trễ từ eligibility → gợi ý, queue depth, pending tuổi cao nhất, dead-letter, job trùng bị coalesce, stale/filtered. Đề xuất demo có gợi ý trong 30 giây với fixture bình thường; đo rồi chốt SLO, không coi là cam kết production.
- Cờ đề xuất `Features:ReportDuplicateReviewEnabled` mặc định false, chi phối enqueue/worker/read route, tách với cờ group/lô đo. Khi flag tắt giữa chừng, worker giữ job đã ghi theo policy; M0 chốt cutoff lúc enable, xử lý khoảng thời gian tắt và backfill tự chọn. Không quét cả production ngay khi API start. Nếu pilot cần gợi ý cho hồ sơ đã có, thêm công cụ chạy bounded một dự án/cửa sổ thời gian sau phê duyệt, hỗ trợ dry-run, checkpoint và resume; chưa thuộc MVP.
- Migration additive, không sửa migration áp rồi. Dữ liệu mới không cascade-delete ảnh, Report, Case hay history dưới danh nghĩa dọn queue. M0 xác nhận retention/hold của các chỉ mục mới, thời gian lưu job/đề xuất, và có cần backfill hay không. Rollback ưu tiên tắt cờ, code cũ vẫn đọc DB đã nâng nếu rehearsal đạt; giữ dữ liệu queue, chưa cho downgrade xóa hồ sơ pending/đề xuất có yêu cầu lưu. Không áp migration hoặc thao tác production trong plan.

## 6. Thứ tự triển khai sau khi được giao

| Mốc | Việc và điểm ra |
| --- | --- |
| **M0 — Chốt contract** | Ghim SHA mới, worktree và writer; kiểm mọi nơi gán dự án/attach evidence/split; chứng minh seam transaction và đường recheck. Chốt actor, cap, tiêu chí ảnh nguồn, stale, backfill/retention và OpenAPI draft. Đồng bộ với FE cấu trúc hàng chờ, UX chưa chọn sẵn và cách revalidate version. |
| **M1 — Durable scan trên SQL cô lập** | Thêm entity/configuration/migration, lease repository; extract truy vấn matching dùng chung theo repository facts. Nối triage + bổ sung ở transaction thật. Thực hiện runner/worker với flag false, retry/backoff; chưa mở API mới đến khi kiểm same-project, dedup và atomicity đạt. |
| **M2 — Queue read và Web integration contract** | Thêm controller/service/repository read, project scope, cursor, stale filtering và no-store. Handoff cách reuse report-details, ảnh private, checkbox và lệnh report-links. Tái sử dụng UI link hiện có; Web changes là việc độc lập của consumer. |
| **M3 — Kiểm xuyên luồng và bàn giao** | Isolated SQL scenario từ tiếp nhận → phân tuyến → scan → GET → PM tick B/bỏ C → link thật → refresh. Chạy migration compatibility, regressions, source evidence, OpenAPI/auth và lane gate. Ghi TRX, kết luận và giới hạn. Không đưa bản lên Ubuntu nếu chưa có yêu cầu phát hành riêng. |

**Dự trù đụng mã khi triển khai:** thêm module Reports/Cases matching queue, options, worker, business facts, configuration/migration; sửa seam ở `CaseWorkflowRepository`, `ReporterLifecycleRepository` và SQL matching; update DI/OpenAPI/handoff/tests liên quan. Giữ Controller → Service interface → Repository interface; repo phụ thuộc persistence facts, không kéo DTO vào repository. Huy giữ một writer cho DbContext/snapshot, canonical OpenAPI/Postman và manifest. Không làm song song migration trên cùng DbContext.

## 7. Kiểm thử cần đạt

| Nhóm | Tình huống và bằng chứng |
| --- | --- |
| Eligibility | Chưa project/thiếu ảnh/GPS invalid/manual/unverified → không có queue; triage hoặc bổ sung đúng thứ tự ngược → queue xuất hiện tự động; ảnh ngoài dự án không được đọc. Kiểm ngưỡng mặc định và tie-break trên SQL thật. |
| Dedupe và đồng thời | A↔B một item; replay triage/supplement; eligible trigger đồng thời; rollback mutation không có job mồ côi; two-worker/expired lease; stale generation không ghi đè; retry cùng key cho lệnh link chỉ ghi một lịch sử. |
| Auth/quyền riêng tư | PM đúng dự án thấy dữ liệu; PM khác dự án/role bị đổi/membership hết hạn bị từ chối; Reporter/SUP/Crew/anonymous bị chặn; cursor khác actor/project bị chặn; private content path cũ bị chặn sau link và path mới đúng quyền. Cookie/CSRF hiện có vẫn đạt. |
| Freshness/approval | PM tick B, bỏ C, only B được chuyển; B đã link tay thì biến mất; đổi Case, split, version cũ, conclude, mất evidence; conflicts re-read trước xác nhận. Nhiều Report vào một Case dùng lệnh cũ; một Report không hợp lệ giữ các Report/case histories còn lại. |
| Read API | 200/empty/limit/cursor/no-store; paging tie-break, không trùng stable rows; trong lần refresh có item mới được đọc từ trang đầu; flag OFF không ảnh hưởng manual GET/link; dữ liệu lỗi không lộ nội dung nhạy cảm. |
| Migration/recovery | Upgrade từ DB cô lập có Report/Case/History/Evidence thật qua workflow; giữ số/bản ghi nguồn và quyền ảnh; model/snapshot/inventory khớp; code cũ trên schema mới; round-trip DB rỗng và hành vi rollback an toàn khi có queue. Không xóa/upsert mock để nhận PASS. |
| CI/contract | Chạy build/analyzer và format các project đổi; HTTP API focused, SQL integration focused, Verify-TestResults/discovery. Nếu thêm route hoặc theory, đồng bộ route ledger, protected-operation expectedNames đúng xUnit và reconcile identity toàn bộ lane ảnh hưởng. Nếu thêm bảng, rà Sandbox/Development Seeder coverage, schema signature, hardcoded migration/table counts và inventory dùng export SQL thật. Giữ gate/assertion. |

Test nguồn nên bắt đầu từ `CaseReportDetailsHttpTests`, `CaseContractWireAcceptanceTests`, suite Reporter intake/lifecycle, test worker và migration. Ghi filter, SHA, TRX và số pass/fail/skip theo lượt duy nhất. Chưa cần chạy toàn bộ API/SQL local nếu phạm vi vẫn tập trung. Pass review 1 đối chiếu quyền, idempotency, stale/rollback; pass review 2 đối chiếu backward compatibility, schema, FE handoff, CI and diff. Bằng chứng Web/browser và production là cột riêng, chưa kiểm.

## 8. Các lựa chọn cần chốt ở M0

- **Đề xuất** triển khai tự dò từ lúc có cả project và ảnh hợp lệ. Nếu muốn dò ngay lúc Reporter gửi khi Case còn Unassigned thì phải quyết định scope riêng; chưa được tự đọc các dự án khác để suy ra đích.
- **Đề xuất** để PM xác nhận thủ công và bỏ tick không lưu quyết định; chọn ảnh đại diện theo thứ tự ổn định và giữ luồng dò tay. Chỉ thêm nút “Không trùng” nếu nhóm muốn lưu quyết định âm và có policy mở lại.
- **Đề xuất** giữ ngưỡng khoảng cách hiện có, giới hạn top 20 trong worker; không thêm cửa sổ thời gian hay tín hiệu AI vào MVP. Khi đo thấy quá nhiều false positives/queries nặng, đề xuất ngưỡng và cách giải thích dựa trên fixture thực tế trước khi đổi.
- **Chưa chốt** retention job/đề xuất, pilot backfill, status/error chính xác của route mới và yêu cầu pin ảnh tại thời điểm link. Các quyết định này do chủ nghiệp vụ/chủ contract duyệt trước khi biến thành code hoặc migration. Bước chuẩn bị kiểm source và fixture độc lập có thể tiếp tục khi đã giao implementation.


## Final local verification

CURRENT_VERIFIED on base 3b821d80 plus the uncommitted task diff. Focused API test run `artifacts/report-duplicate/trx/api-resume.trx` passed 361/361. It includes the new worker/queue HTTP journeys, actual triage and supplement producers, PM-only scope, cookie GET, A/B pair uniqueness, selection-only link/replay, transaction rollback, competing claims, expired lease, obsolete generation, downgrade guard and the existing case-detail/anonymous/source-evidence gates. The isolated upload records are SQL fixtures; upload provider and Android/browser acceptance were not tested by these cases.

`sql-resume.trx` passed 27/27 covering Sandbox seed guards, schema/model/snapshot/trigger inventory, migration discovery and repeated Development seed coverage. `unit-resume.trx` passed 1544/1544. The exact old-source compatibility harness `compat-resume.trx` passed 1/1, checking auth, SQL reads and CSRF with the candidate upgrade. These are distinct final suites. Earlier interrupted/superseded runs are not added to those counts.

TRX result gates passed separately for these four suites. Discovery passed for 269 API classes and 128 SQL classes plus 54 separately assigned SQL methods. Three new exact executed xUnit identities were added to the owning lanes, including the anonymous-boundary theory generated from the new OpenAPI path. Existing identities were preserved. This is local verification, not full new GitHub reconciliation.

Schema export from real SQL reports 227 application tables and 35 migrations, latest 20261220191419_ReportDuplicateReview. Sandbox fingerprint 7922E0D3446C4ED8DB97728E2821F03C88A907A7231C683F24D3C0F7BCAA63A0 was copied from the observed export. Both seed catalogs include the two new tables with explicit empty operational-data rationale. Old applied migrations were retained. Scaffolding removed 14 historical owned-FK Restrict annotations; these were restored before the SQL checks.

Two self-review passes completed. Pass 1 reviewed transaction placement, persisted generation/lease ownership, live authority, pair upsert and unchanged link history. Pass 2 reviewed exact new-route OpenAPI against runtime, preserved legacy OpenAPI operations, DTO/repository boundary, source excerpts, seed/schema coupled gates, new xUnit identities and file scope. Focused whitespace format verification and git diff check passed. External review was not requested. Remaining product limits are no historic backfill, no durable negative/dismiss action, no automatic physical duplicate verdict, a top-20 bound per scan, and one representative source image per report. Source identity pins invalidate stale queue entries; old items are retained with no deletion job.

Delivery is local source and Web handoff at deploy/fe-handoff/REPORT-DUPLICATE-REVIEW-WEB.md, with .http and Postman examples. Feature defaults OFF. Owner subsequently authorized commit/push to develop after pre-push CI checks. Web/Mobile changes and Ubuntu rollout remain outside this delivery.


## Pre-push CI diagnosis

The exact baseline SHA 3b821d80 has two separate attempt-1 CI runs. Develop run 50628433929 completed successfully with 24 jobs. Deploy run 50630735002 failed in API lane 9 and its aggregate. The original deploy artifact is retained under artifacts/ci-3b821d80-deploy/api9-original, unchanged.

Both failed theory cases are H3FieldInspectionWorkflowHttpTests.Actual_FIELD_wire_unknown_intake_task_upload_supplement_and_current_authority_are_scoped with genericDownload true/false. Each threw SQL deadlock 1205 from the test's explicit ObserveCalendarAsync call. The journey's test host also registered H6NotificationWorker, which independently observes calendar and clocks on the same SQL database. The fixture now removes that hosted scheduler in its two hosts while preserving the explicit real dispatcher/calendar calls and every assertion. Production worker, SQL policy, CI filters, gates, skip and timeout are unchanged. The screenshot commit badge includes the failed deploy run; the successful develop run alone does not establish success of all checks attached to the SHA.

Pre-push validation checks the exact new theory identity from original local TRX, preserves all old expectedNames, and confirms original OpenAPI paths/schemas are unchanged. Both seed assessments were compared to baseline with no old entries removed or rewritten. All inventory source hashes matched files on disk. Documentation/guidance, CI workflow, TRX tooling and 12 lane-gate fixture checks passed. Full solution restore completed, including MobileFixture references. No fixture stack was modified by restore.

Final pre-push results: H3 CI regression class passed 11/11 with both original deadlocked cases included. Full solution format after restore passed with exit 0 and no findings. Exact-SHA develop baseline CI has 24 successful jobs; separate failed deploy CI was diagnosed from the original TRX. New GitHub CI for this delivery is unverified.
