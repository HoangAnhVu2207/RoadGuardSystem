# RoadGuard Web · Tích hợp API PM và Supervisor

## Phạm vi bản bàn giao

Web bắt đầu từ `4.1.0-fe-handoff.4+pm06`. Tài liệu này tập hợp cách nối màn hình từ đợt 06 tới tuyến R4, B6 theo vị trí quay và PM11. Đối chiếu mã nguồn BE nhánh `anh`, nền `2e57a3e2`, cùng OpenAPI trích trực tiếp từ ZIP `ROADGUARD-WEB-MOBILE-DOT-06-IMPLEMENT.zip`. PM11 cần build mới và nâng schema RC4 trước khi bật xác minh sự cố. Tình trạng máy chủ phải được kiểm bằng Swagger và tài khoản QA của đúng vai trò. Bản HTML `goatH` tiếp tục dùng mock đến khi nối API.

- Ưu tiên kết quả HTTP từ môi trường đích khi nghiệm thu. Dùng hợp đồng đợt 06 cho schema nền, [R4/B6 ngày 16/12](../2026-12-16-route-setup/WEB/R4-B6.md) cho tuyến và bay theo vị trí, [PM11 OpenAPI](WEB/openapi.yaml) và [PM11 UI flow](WEB/ui-flow.yaml) cho giao đo, tiến độ và ngoại lệ. Hai tệp `lan2-overrides` trong ZIP chỉ áp dụng cho Docker R4 Lần 2. W32 chế độ mới thay cách dùng `requiredStrips` trong override cũ.
- Trong OpenAPI, `operationId` là khóa truy xuất tài liệu. `Wxx` là mã tích hợp, còn URL dùng đúng phương thức và đường dẫn. Với màn ngoài hợp đồng đợt 06, đối chiếu operation trong Swagger môi trường trước khi bật nút ghi.
- Giao cho Codex FE chia theo cụm trong tài liệu này. Thêm vào `AGENTS.md` của repo Web quy tắc nguồn hợp đồng, phân quyền, ETag, lỗi theo trường và QA. Có thể lập mock trước, nối client bằng cùng adapter khi BE sẵn sàng. Kịch bản chạy chung xem [QA toàn vai trò](QA-TAT-CA-VAI-TRO.md).

## 1. Kết nối, quyền và xử lý lỗi

1. Dùng HTTPS và ưu tiên cùng origin qua reverse proxy để giữ cookie. Gọi `GET /api/v1/auth/web/csrf`, sau đó `POST /api/v1/auth/web/login` với `{email,password}` và header `X-CSRF-TOKEN` do API cấp. Gọi lại CSRF khi đã có phiên. Đọc `GET /api/v1/auth/web/session` để lấy `user.id`, `user.role`, `mustChangePassword` và thông tin phiên. Khởi tạo layout theo `PM` hoặc `SUPERVISOR`. Dùng `credentials: "include"` nếu cần gửi cookie tới API origin đã cấu hình. Web dùng cookie HttpOnly, Secure và SameSite Lax. Header Authorization kích hoạt luồng bearer của BE, nên HTTP client Web cookie chỉ gửi cookie.
2. Gửi CSRF cho lệnh Web làm thay đổi dữ liệu. Khi phiên hết hạn và có thể gia hạn, gọi CSRF rồi `POST /api/v1/auth/web/renew` một lần cho các request đang chờ. Nếu 401, yêu cầu đăng nhập lại. `POST /api/v1/auth/web/logout` dùng CSRF và Idempotency-Key, trả 204. Xóa cache dự án/kết quả khi tài khoản hoặc dự án đổi. Tôn trọng `mustChangePassword` qua endpoint `/api/v1/auth/change-password` theo Swagger.
3. PM thao tác trong dự án được phân quyền. Supervisor điều phối Reporter, trả/duyệt kế hoạch và xác nhận cuối. Với Crew/Sửa nhanh Supervisor chỉ đọc đúng dữ liệu BE trả. Chọn thao tác theo `actions` hoặc cờ khả dụng, quyền và phiên bản của nguồn đọc. Đối chiếu cookie eligibility và schema Swagger trước khi nối các màn phụ nằm ngoài bảng đợt 06.
4. Lưu nguyên header ETag kể cả dấu nháy. Gửi `If-Match` từ đúng nguồn đã dùng để xem xét. Mỗi ý định ghi có Idempotency-Key mới, dùng UUID để tương thích các endpoint yêu cầu UUID. Khi mất phản hồi, gửi lại đúng body, khóa và If-Match. Khi đổi ý định sau xung đột, đọc lại rồi dùng khóa mới. Sau ghi, cập nhật lại danh sách và chi tiết có liên quan.
5. Hiển thị lỗi theo `code` trong ProblemDetails, `errors` theo trường, `issues[]` nếu có và `correlationId` ở phần hỗ trợ. 401 xử lý phiên, 403 xử lý quyền/CSRF, 404 hiện hồ sơ không khả dụng, 409 giữ nháp và đọc nguồn, 412 bắt tải lại phiên bản, 422 tô đúng trường, 428 xem lại các header bắt buộc, 429 chờ `Retry-After` nếu có, 503 hiện phụ thuộc chưa sẵn sàng. Không giả lập thành công khi mất kết nối.
6. Các cursor server là chuỗi opaque, lưu cùng vai trò/phạm vi/bộ lọc/`limit` tương ứng. Chỉ hiện “Tải thêm” khi có cursor. Khi đổi dự án, tuyến, người, trạng thái hoặc kích thước trang, lấy lại trang đầu. Các endpoint phụ có thể dùng `pageSize` hoặc `offset`; dùng thông số riêng của endpoint. UI dùng thời gian có offset, hiển thị giờ địa phương và gửi ISO 8601 có múi giờ. Trạng thái trễ theo dữ liệu server.

## 2. Bố trí màn hình đề xuất

| Nhóm | PM | Supervisor |
|---|---|---|
| Tổng quan, Dự án & tuyến | Chọn dự án → tổng quan, Work package, tim tuyến/bề rộng → tuyến R4 → chính sách → nhân sự. | Phạm vi dự án theo quyền, xem tuyến, tiếp nhận hồ sơ hình học chờ xác nhận và đọc bản chính sách ghim trên hồ sơ. |
| Điều phối hiện trường | Phân công Crew theo tuyến/người, theo dõi hồ sơ và hạn, đổi Crew khi được phép, giao Drone theo chặng. | Đọc tiến độ Crew và cảnh báo trong dự án được cấp quyền. |
| Xử lý hư hỏng | Xác minh một màn Case, thẩm định AI, Kho lỗi và heatmap, kết quả đo và Fast Track. | Hàng chờ Reporter trước điều phối, lựa chọn tuyến đúng phạm vi hoặc yêu cầu bổ sung, tra bằng chứng dự án. |
| Sửa chữa | Trình phương án, giao gói NORMAL, hậu kiểm từng dòng sau khi cả vòng nộp đủ, theo dõi công bố. | Duyệt/trả cả phương án, đọc ảnh NORMAL, xác nhận cuối W31. Với Fast Track chỉ xem kết quả PM duyệt trước khi xác nhận đợt. |
| Báo cáo & hồ sơ | Chỉ số theo dự án, timeline theo hồ sơ, thông báo cá nhân. | Cùng cụm đọc theo quyền, mở hồ sơ gốc để thực hiện các thao tác nghiệp vụ. |

Ghim dự án đã chọn trong URL/state. Dùng tab theo đối tượng nghiệp vụ và giữ tab/bộ lọc khi quay lại. Nếu có quyền xem mà chưa có dữ liệu, hiện lý do và link tới bước chuẩn bị. Tên tiếng Việt dùng cho trạng thái và loại lỗi. Mã hồ sơ, UUID và giá trị gốc của m/m²/m³ giữ trong dữ liệu. Hiển thị số bằng định dạng Việt Nam.

## 3. Dự án, nhân sự và hình học

- Nạp danh sách dự án theo quyền bằng `GET /api/v1/projects`, sau đó `ListProjectOverviews` với 1–100 `ids`. Thẻ tổng quan đọc riêng từng projectId và các trường trạng thái khả dụng như `lengthAvailability`. “Tất cả dự án” có thể hiện thẻ từng dự án. Tổng chỉ số, thời điểm chốt chung và hàng việc ưu tiên liên dự án cần BE cấp nguồn riêng.
- Mở Work package qua `GET /api/v1/projects/{projectId}/work-package`. Khi tạo nguồn mới, dùng dự án, đoạn đường, hệ tuyến, dự thảo hình học, Preview, Submit, Supervisor Confirm (hoặc Reject trả PM), tập phân đoạn và Publish. Các đường dẫn hình học nằm dưới `/api/v1/projects/{projectId}`; xem bảng API phụ cuối tài liệu.
- Sau publish, gọi `ListProjectRoutes`. BE tự tạo khi nguồn hiện hành tạo được một đường liên tục duy nhất và dự án chưa có tuyến. Nếu danh sách rỗng hoặc dự án đã publish trước đó, PM đọc `ListRouteCandidates` rồi tạo tuyến bằng `sections[]` gồm `roadSectionId`, `roadSectionVersionId`, `segmentSetId`, `reverseSection`, theo thứ tự yêu cầu. Khi có nhánh, PM xem bản đồ và xác nhận thứ tự/chiều. W39 đọc `routeId`, tim tuyến theo `[lng,lat]`, các khoảng `fromM/toM/widthM`, `geometryVersion`, ETag và `sourceCurrent` khi BE có trả. PUT cùng `routeId` để cập nhật, dùng ETag W39. Khi `sourceCurrent=false`, giữ bản xem lịch sử, hiện bước xử lý lại nguồn trước giao mới. Với 422 có `ordinal`, trỏ đúng dòng. `route_setup_schema_unavailable` là lỗi môi trường.
- Vẽ đúng hai đường mở từ tim tuyến, lệch vuông góc `widthM/2` mỗi bên theo mét. Tính trong hệ tọa độ mét rồi đổi về lng/lat để vẽ. Làm mượt chỗ đổi rộng ở layer hiển thị. Lý trình và phiên bản gửi BE lấy nguyên từ dữ liệu nghiệp vụ.
- `ListProjectMembers` cho danh sách thành viên. `ListProjectMemberContacts` cho liên hệ theo quyền. `ListEligibleProjectMembers` dành cho thêm vào dự án. W40 là danh sách người đủ điều kiện giao việc theo tuyến và vai trò. Từ thẻ Crew dùng `member.userId` vào `W17?routeId=…&crewId=…`, giữ bộ lọc qua từng trang. Giữ riêng `membershipId` cho dòng thành viên và `userId` cho thao tác dùng danh tính. Supervisor mới sử dụng lịch sử thành viên khi API cho phép.

## 4. Từ Reporter tới Kho lỗi

- Supervisor vào W36 → W07 theo từng report của Case. W07/W08 dùng mã phiên bản đoạn đường cho lựa chọn điều phối. Kiểm GPS tươi và phạm vi tối đa 60 m tới tim tuyến trong hai đầu tuyến, áp dụng cho mọi điểm Reporter trong Case. Lựa chọn dự án/tuyến hợp lệ rồi gửi W08 theo evaluationVersion và ETag, hoặc W09 khi cần bổ sung. W41 mở ảnh với đủ `caseId/reportId/fileId`. Dùng nội dung hiển thị công khai đã được Supervisor xác nhận khi yêu cầu bổ sung.
- PM mở W37. Nếu trả `routeId` Crew hợp lệ, đưa vào nháp W19 FIELD hoặc W32. Nếu null và nhiều `candidateRouteIds`, chọn bằng bản đồ W39 và kiểm `sections[].roadSectionVersionId` với điểm W37. Chọn rõ trong form rồi gửi `verificationTargets[].{caseId,reportId,pointId}`. BE kiểm route/target khi tạo. W37 chưa có lệnh lưu lựa chọn độc lập. Với thẻ kết quả FIELD đã đồng bộ, xác nhận tuyến từ nguồn thực tế trước W14/W15. Không chọn ứng viên đầu bằng mảng hoặc tráo mã đoạn với mã tuyến.
- W10 là một màn Case, nhóm `reports[]` theo Report và tự mở nhóm thiếu điểm. Một Report mới là một điểm, “Thêm lỗi phản ánh” tạo Report riêng. Trong thẻ có lỗi chưa có mã, PM dùng W14 chọn lỗi cùng tuyến rồi W15 LINK hoặc dùng CREATE. W15 có thể SPLIT nguồn đã gắn khi đủ căn cứ. Dùng `sourceIds` theo `pointId` của thẻ và ETag của W14. W35 mở bằng chứng qua cặp `fileId/sourceId`. Đọc lại W10 sau mỗi quyết định. Chỉ chốt một lần bằng W11 khi đủ điều kiện, gửi `outcome,defectIds,evidenceIds,reason` và ETag W10. Với nguồn chưa sẵn sàng xử lý `source_not_ready` theo trạng thái thẻ.
- Cặp W10/W46 không có phiên đọc nguyên tử chung. W10 ETag dành cho W11. W46 `reportIds/defectIds` là mảng cấp Case và ETag cho W45. W10 cho ánh xạ FIELD theo điểm ở thời điểm đọc. Sau gộp/tách/xung đột, đọc lại cả hai, kiểm Report còn thuộc Case và yêu cầu người dùng xác nhận lại đích. Không so ETag hai endpoint với nhau. Chưa có snapshot kết hợp đủ cho mọi nguồn để dùng W45 làm công bố mặc định. Nếu luồng công bố cũ còn được phép, gửi theo recipient đã xác minh, các ID phù hợp và If-Match W46. Server tính/kiểm phạm vi lại. Nếu mơ hồ giữ nút công bố tắt.
- Ví dụ **dữ liệu mẫu**. A được báo bởi R17 (người 1) và R18 (người 2), B bởi R19 (người 1). W10 có nhóm R17/P17→D-A, R18/P18→D-A và R19/P19→D-B khi cùng Case. Nếu tách ra, đọc lại từng Case mới. W46 của Case ban đầu có ba reportIds và hai defectIds cấp Case. PM chấp nhận Fast Track D-A vẫn chưa công khai ảnh. Sau W31 đợt chứa A, chỉ R17 và R18 được xem “Đã sửa xong” và ảnh sau sửa của A. R19 chỉ thấy B và chưa hoàn tất. Sau W31 gói NORMAL của B, R19 được xem ảnh sau B. Đối với W45 cũ, khi A/B theo luồng tự công bố W31 thì Web không gửi yêu cầu; nếu cần mô phỏng nhánh legacy hợp lệ, thử theo từng Report với ánh xạ hiện hành.
- W14 kho lỗi theo tuyến, W16 heatmap theo `[from,to)` ngày địa phương. Đếm lỗi đã xác nhận theo defectId; ảnh, báo trùng, nguồn AI chưa duyệt và vùng vá đạt không làm tăng lượng lỗi. W44 liên kết lỗi tái phát mới với lỗi và gói CLOSED trước đó, giữ hai mã và lịch sử.

## 5. Crew, chính sách và PM11

- W01 đọc danh mục sáu mã đang hoạt động. Danh mục cố định, khi thiếu mã chặn phát hành và báo `catalog_mismatch`. W02 cho biết đủ chính sách chưa. PM tạo nháp W03, đọc W04, phát hành W05; W06 đọc revision ghim trên nhiệm vụ cũ. Project phải sẵn sàng trước khi tạo khảo sát/đo/FIELD hoặc giao gói NORMAL. Khi phiên bản hiện hành đổi trước giao, hiện bản mới để PM xác nhận. Nhiệm vụ đã giao dùng revision của lần giao. Ổ gà nhỏ phải đạt dài, rộng, sâu, thể tích và checklist. Mobile tính nhanh hình học; PM xem giá trị và số đo gốc.
- SURVEY một Crew, toàn tuyến, có thể hoàn tất với 0 lỗi. MEASURE gộp nhiều lỗi cùng tuyến. FIELD nhận các điểm Reporter hoặc `{sourceResultId,pointId}` để xác minh bằng chứng đã khóa. NORMAL đi từ W28. PM có thể lọc bản đồ và tick chọn W14 theo defectId, kể cả qua nhiều trang. Build PM11 dùng `canAssignMeasurement` và `measurementBlockReason`. Nếu chưa có policy, giữ lựa chọn và mở màn thiết lập.
- Ví dụ W19 `{kind:"MEASURE",routeId,defectIds:[D01,D02,D03,D04,D05],verificationTargets:[],endsAt}`. Dùng UUID thật. W19 tạo DRAFT. Mở W18 → W02 → W40 CREW. W20 `{crewId,expectedRevisionId}` + ETag W18 + Idempotency-Key. Chỉ sau thành công thì hiện đã giao và tuyến bị giữ. Khi PM11 trả `issues[]`, định vị tab và trường theo `section/field` rồi đánh dấu từng defectId. Ví dụ D02 đổi trạng thái, D04 đổi điểm: 409 `task_scope_changed`, giữ nháp và cả bộ lựa chọn, tải lại W14/W18. Khi `snapshot_outdated` hoặc thay phạm vi lỗi, lập W19 mới sau khi PM kiểm. Với đổi người hay revision trước giao, chọn lại và gọi W20 sau xác nhận. Khi `route_busy`, dùng `heldByTaskId` nếu có quyền.
- Một tuyến làm lần lượt khảo sát/đo/sửa. NORMAL giữ khóa tới xác nhận W31. Trễ hạn vẫn nhận dữ liệu, phân biệt “Trễ hạn” và “Đã nộp trễ”, giữ lịch sử. W42 chỉ sửa hạn khi đã quá hạn, Crew chưa nhận và BE cho phép. W21 chuyển tối đa một lần khi A chưa nhận (gồm A đã từ chối); popup duy nhất xác nhận đã gọi, nêu dùng hết lượt. Hủy popup không gửi request. Sau W21, B chỉ có nút nhận. Tất cả Crew nhận online sau tải và kiểm bundle; hồ sơ nguồn của phân công cũ bị từ chối.
- W22 mở từng kết quả đã đồng bộ theo task. W23 ACCEPT, TO_NORMAL hoặc VERIFY_AGAIN theo quyền và trạng thái. TO_NORMAL giữ mã lỗi. VERIFY_AGAIN theo kết quả đã đồng bộ tạo điểm cho FIELD khi tuyến rảnh. Trường hợp PM11 sự cố không có resultId nằm trên W18, dùng `incidents[]`. Khi BE cấp `REQUEST_VERIFICATION`, PM gửi lý do và chính Crew chụp 3–5 ảnh hiện trạng. Khi `CONCLUDE`, PM kết luận `NEEDS_NORMAL` hoặc `CONDITION_REPAIRED` theo bằng chứng. Hai lệnh dùng If-Match từ version sự cố bọc nháy, độc lập ETag task, và Idempotency-Key. Ảnh M06 mở theo `contentUrl` cùng phiên Web. Bằng chứng hiện trạng có vai trò riêng. Kết luận nội bộ này không tính m³ Fast Track, không mở ảnh cho Reporter và không thay quyền W31. Trường hợp chưa chứng minh được khóa bộ trước sửa tiếp tục điều tra.

### Form chính sách và dữ liệu đo

W02 trả `headRevisionId`, `latestDraftId`, `ready`, `missingCodes` và quyền sửa. PM dùng mã phiên bản gốc để lập W03. Khi chưa có phiên bản, gửi `baseRevisionId: null`. W03 kiểm đủ sáu mã ngay lúc lập nháp. Có thể lưu nháp form cục bộ khi chưa đủ. W04 đọc lại nội dung và ETag của nháp. W05 dùng ETag này và gửi `baseRevisionId` cùng `reason`. Tải lại W02 sau 201. Supervisor xem W06 theo revisionId của hồ sơ được cấp quyền.

Ví dụ W03 cho dự án mới. Các số bên dưới chỉ dùng kiểm thử kiểu dữ liệu. PM xác định ngưỡng thực tế.

```json
{
  "baseRevisionId": null,
  "rules": [
    {"code":"POTHOLE","mode":"CONDITIONAL","maxLengthMm":500,"maxWidthMm":300,"maxDepthMm":50,"maxVolumeM3":"0.0075","checkIds":["SAFE"],"methodRef":"PATCH"},
    {"code":"LONGITUDINAL_CRACK","mode":"CONDITIONAL","maxOpeningMmExclusive":"3","checkIds":["SAFE"],"methodRef":"SEAL"},
    {"code":"TRANSVERSE_CRACK","mode":"NORMAL_ONLY"},
    {"code":"ALLIGATOR_CRACK","mode":"NORMAL_ONLY"},
    {"code":"OBLIQUE_CRACK","mode":"NORMAL_ONLY"},
    {"code":"REPAIR_PATCH","mode":"OBSERVE"}
  ],
  "methods": [{"ref":"PATCH","text":"Vá ổ gà theo phương án được duyệt"},{"ref":"SEAL","text":"Trám khe theo phương án được duyệt"}],
  "validUntil": null
}
```

- `CONDITIONAL` chỉ dùng cho ổ gà, nứt dọc và ngang. Mỗi dòng cần `methodRef` trỏ đúng phương pháp, `checkIds` duy nhất có SAFE. Ba mã này cũng cho phép NORMAL_ONLY hoặc OBSERVE. Các mã còn lại dùng chế độ như mẫu. Khi tắt xét nhanh, bỏ hẳn ngưỡng, checklist và methodRef trên dòng.
- Ổ gà dùng ba số nguyên mm dương, thể tích giới hạn dạng chuỗi thập phân dương tối đa 9 chữ số sau dấu chấm. 500 × 300 × 50 / 1.000.000.000 = 0,0075 m³. Crew nhập ba kích thước, Mobile tính thể tích. Nứt dọc/ngang so độ mở **nhỏ hơn** ngưỡng chuỗi dương. Khi bằng ngưỡng thì chuyển xử lý theo kế hoạch. Dữ liệu PM11 cho nứt xiên dùng `lengthM` và `maxOpeningMm`, nứt da cá sấu dùng `areaM2`. Hai loại này chỉ đi NORMAL.
- Trên W18, hiển thị đúng số chờ do BE trả. Một lô 5 dòng chỉ được chấp nhận 4 vẫn còn 1 việc. Khi cùng lúc có sự cố, dùng ID để nối thẻ với nghĩa vụ tương ứng, tránh cộng trùng.

### Xử lý từng trường khi giao và xác minh

| Nhóm và điều khiển | Phản hồi và thao tác tiếp theo |
|---|---|
| `defects.defectIds` | `empty`, `duplicate`, `out_of_scope`, `not_verified`, `defect_resolved`, `defect_closed`, `unavailable`, `section_changed`, `section_expired`, `measurement_pending_review`. Dùng ID để đánh dấu dòng và đọc lại dữ liệu của dự án. |
| `defects.point`, `defects.code`, `defects.severity`, `defects.photoFileIds` | `invalid_point`, `point_changed`, `type_not_measurable`, `type_changed`, `severity_changed`, `evidence_changed`. Hiện dữ liệu mới cho PM đối chiếu trước khi lập lại nháp. |
| `route.routeId`, `route.geometryVersion` | `route_unavailable`, `warranty_expired`, `geometry_changed`, `route_busy`. Đọc W39. Khi bận, dùng `heldByTaskId` để mở W18 nếu có quyền. |
| `policy.expectedRevisionId` | `policy_incomplete`, `stale_policy`, `required`. Mở W02 và chờ PM xác nhận phiên bản. |
| `crew.crewId`, `schedule.endsAt`, `task.taskId` | `crew_ineligible`, `deadline_elapsed`, `not_draft`, `snapshot_outdated`. Đọc W40 hoặc W18 và giữ dữ liệu đang nhập. Nháp cũ thiếu dấu cần lập lại. |

Lỗi 412 yêu cầu đọc lại phiên bản. Khi thiếu `issues[]`, xử lý theo `code` và hiện `correlationId` nếu cần đối soát. Khi mất phản hồi, phát lại đúng thân yêu cầu, If-Match và Idempotency-Key của lần gửi. Dùng khóa mới sau khi sửa ý định. Mỗi lần làm mới cần một thao tác xác nhận của PM trước khi giao.

#### Sự cố sau Fast Track

Luồng áp dụng khi M07 từ chối bộ ảnh trước của hồ sơ `FAST_TRACK` với `recoveryAction=CHECK_BEFORE_SOURCE` và Crew báo sự cố đủ điều kiện. Trên W18 hiển thị thẻ cho PM theo `incidentId` và gắn về dòng qua `defectId`, `localDefectId` hoặc `verificationTargetId`. Thẻ có thể xuất hiện trước khi có resultId. Hiện `reason`, `rejectionCode`, `beforeLockProven`, `point`, `conditionEvidence` và lịch sử lượt xác minh. Supervisor chỉ thấy số lượng chờ trong phần tiến độ. Dùng chính `actions[]` do BE cấp. Nếu W18 từ phiên bản cũ thiếu `incidents[]`, giữ chức năng xem, giao và duyệt đang chạy theo Đợt 06.

| Trạng thái | Xử lý Web |
|---|---|
| OPEN | Hiện bằng chứng còn kiểm được và vị trí nếu có. Khi có `REQUEST_VERIFICATION`, PM ghi lý do để yêu cầu chính Crew xác minh. |
| VERIFY_REQUIRED | Hiện đang chờ Crew nộp bộ ảnh hiện trạng của lượt `verificationAttemptId`. |
| REVIEW_REQUIRED | Mở riêng 3–5 ảnh hiện trạng qua M06. PM có thể yêu cầu lượt mới hoặc kết luận nếu BE cấp thao tác. |
| CONCLUDED | Hiện quyết định `CONDITION_REPAIRED` hoặc `NEEDS_NORMAL`, lý do và lịch sử. Đọc lại tiến độ W18. Với `NEEDS_NORMAL`, dùng cùng mã lỗi trong quy trình NORMAL khi tuyến rảnh. |
| RECOVERED | Hiện hồ sơ gốc đã đồng bộ thành công. Mở kết quả thông thường trên W22 khi có. |

Hai lệnh sự cố dùng Web cookie, CSRF và Idempotency-Key. If-Match lấy từ `incidents[].version` và đặt trong dấu ngoặc kép. Nếu 409 hoặc 412, đọc lại thẻ qua W18. Lưu ETag mới sau HTTP 200. Trong vòng đang mở, các thao tác khắc phục diễn ra ở chính nhiệm vụ hiện tại. W22/W23 tiếp tục cho các dòng thường. Trình bày kết luận hiện trạng độc lập với phê duyệt khối lượng, ảnh trước thi công và công bố Reporter. Khi kết luận thiếu căn cứ, dùng Yêu cầu xác minh lại nếu được cấp hoặc giữ hồ sơ mở.

| operationId | Lệnh trong P/crew-tasks/{taskId} | Nội dung Web |
|---|---|---|
| W18IncidentRequestVerification | POST /incidents/{incidentId}/request-verification | Gửi `reason`. Tải lại W18, hiển thị lượt mới. |
| W18IncidentConclude | POST /incidents/{incidentId}/conclude | Gửi `decision`, `reason`, thêm `severity` khi cần tạo lỗi mới chuyển NORMAL. Tải W18 và W14. |
| M06 | GET /evidence/{fileId} | Lấy fileId từ conditionEvidence của lượt đang xem. Đọc contentUrl. |
| CrewTaskEvidenceContent | GET /evidence/{fileId}/content | Dùng URL do M06 trả cùng cookie được cấp quyền. Hủy URL blob khi đóng hồ sơ. |

## 6. NORMAL, đợt Fast Track và Reporter

- W24 mở danh sách bản trình. W25 gửi một lần cho cả gói, gồm tuyến, các lỗi NORMAL kèm phương án/khả thi và các kết quả Fast Track PM đã duyệt cần đưa vào đợt. Trình lại nguyên danh sách cùng `previousRevisionId` của bản RETURNED. Nếu chỉ Fast Track, cho phép `items: []` khi đủ các result ID hợp lệ và BE trả đúng cờ. Web không dựng lịch hay nút giao Crew cho đợt chỉ Fast Track.
- W27 Sup soát từng dòng NORMAL trên UI rồi gửi một quyết định cho cả đợt với ETag W26. Một RETURN trả toàn bộ phương án. Với bản hợp lệ PM mới W28 giao một Crew và một task; W43 rút cả kế hoạch trước giao khi đủ trạng thái. Sau W28, đi W18/W21 cho phân công. Gói đã giao hợp lệ trong hạn bảo hành tiếp tục đến lúc Sup xác nhận, kể cả phải làm lại sau hết bảo hành.
- W29 mở gói thi công, vòng, lịch sử, quyền và ETag. Dòng NORMAL đã duyệt có thể nộp bằng chứng sửa mà không đo lại. Lỗi mới phát hiện khi đi sửa vẫn theo quy tắc đo của nhiệm vụ. PM chỉ W30 khi cả vòng nộp đủ. Có thể ACCEPT dòng đạt, REWORK dòng phải sửa hoặc VERIFY_AGAIN khi cần ảnh hiện trạng. Giữ dòng đạt và bằng chứng vòng trước. Cùng Crew và cùng gói xử lý vòng tiếp theo. Lý do và `nextEndsAt` khi cần dùng nhất quán cho vòng kế tiếp. Sau mỗi dòng tải lại W29, sử dụng phiên bản mới.
- W31 là lệnh Supervisor cuối. Gói NORMAL gửi `{planRevisionId,round}` và ETag W29. Đợt chỉ Fast Track gửi `planRevisionId`, bỏ `round` hoặc để null theo hợp đồng, lấy ETag W26. Chỉ bật theo cờ từ BE. Sau thành công, đọc lại chi tiết, kiểm Reporter. Nghiệp vụ Reporter chỉ hiển thị Đang xử lý, Đã tiếp nhận, Bị từ chối, Đã sửa xong. Sau W31 mới hiển thị ảnh sau sửa được phép của lỗi đó, kể cả lỗi Fast Track. Không dựng trạng thái “Đang sửa” từ Crew online/offline.

### Thao tác Supervisor và nguồn phiên bản khi ghi

| Màn hình | Dữ liệu trước khi bấm | Ghi và làm mới |
|---|---|---|
| Điều phối | W36 → W07 theo reportId → W41 từng ảnh. Hiện khoảng cách và lý do ứng viên bị loại. | W08 gửi `{reportId,projectId,routeId,evaluationVersion}` và If-Match của Case từ W07. Sau 200 tải W36, PM kiểm W37. Nếu 412 thì tải lại W07 và chọn lại. |
| Cần Reporter bổ sung | W07 của đúng Report, xem trước nội dung sẽ gửi. | W09 dùng phiên bản Case, `{reportId,reasonCode,message}`. Sau trim reasonCode 1–100 và message 1–1.000 ký tự. Sau 201 lưu requestId, mở lại cùng Report khi có phản hồi và đánh giá lại vị trí. |
| Duyệt phương án | W24 → W26, mở bằng chứng W35 theo cặp ID. Chỉ đánh giá dòng NORMAL, hiển thị riêng Fast Track. | W27 gửi một lần với If-Match W26. Tải lại W26. Nếu RETURNED hiển thị nhận xét cho PM. Nếu APPROVED cho PM chuẩn bị W28. |
| Nghiệm thu cuối | NORMAL dùng W29 của vòng hiện hành. Đợt thuần Fast Track dùng W26. Kiểm cờ cho phép trước khi xác nhận. | W31 dùng ETag tương ứng. Sau 200 đọc lại gói, khóa tuyến và dữ liệu Reporter của từng người báo. Nếu xung đột thì tải lại, yêu cầu người duyệt xem lại thay đổi. |

Ví dụ W27 trả một phương án có hai dòng NORMAL. Mỗi ID mẫu cần thay bằng UUID của bản đang mở. PM có thể đọc lý do trên đúng dòng thứ hai và trình lại cả phương án.

```json
{
  "planRevisionId": "00000000-0000-4000-8000-000000000101",
  "items": [
    {"defectId":"00000000-0000-4000-8000-000000000001","decision":"PASS","reason":null},
    {"defectId":"00000000-0000-4000-8000-000000000002","decision":"RETURN","reason":"Cần làm rõ biện pháp xử lý phần nền."}
  ]
}
```

PM dùng W25 với `items[].{defectId,method,feasible,checkIds}` cùng `fastTrackResultIds` và `previousRevisionId` nếu trình lại. W28 dùng ETag của W26 đã duyệt, W02 cho expectedRevisionId và W40 cho crewId. Giao một lần cho cả gói. W43 và W44 đọc lại W26 của gói liên quan trước khi ghi.

**Hai lỗi phiên bản dễ gặp** khi viết client chung cho PM. W23 lấy `version` của chính dòng W22. W30 lấy `rows[].version` của attempt trong W29. Gửi mỗi giá trị version trong dấu nháy đúng một lần qua If-Match. ETag toàn gói W29 dùng cho W31 NORMAL. Khi W30 mở vòng mới sau hạn, lấy `nextEndsAt` đã thống nhất cho cả vòng, kể cả khi lệnh cuối là ACCEPT và một dòng trước đó cần làm lại.

## 7. B6, AI và ảnh

- W39 → chọn chặng 0–3.000, 3.000–4.000 m cho tuyến 4 km. PM chọn `LEFT_LANE` và `RIGHT_LANE` cho khoảng đầu, `CENTER` cho khoảng cuối. Mỗi vị trí một legId/clip. W40 role OPERATOR → W32 gửi `planMode:"MISSION_POSITIONS"`, `routeId,operatorId,geometryVersion,legs[],verificationTargets`; xem [body mẫu 4 km](../2026-12-16-route-setup/W32-4KM.json). Dải cấu hình sẵn chỉ cần cho chế độ cũ. Trên UI nhóm theo cặp `(fromM,toM)`, giữ legId riêng, dễ thấy số chặng và số clip.
- W38/W33 hiển thị nhận file, GPS, phủ chặng, tình trạng AI và `pendingStripReviews` riêng. `confirmDroneStrips` sau đối chiếu clip hiện hành, dùng reviewId và ETag W33. W34 dùng `{legIds,reason}`, chỉ yêu cầu đúng leg. Nhận lại yêu cầu theo parentLegId và mã BE cấp. `geometry_changed` đọc lại W39 và xác nhận lại nháp. `route_projection_unavailable` cần dữ liệu nguồn BE.
- W12 mở theo missionId của W33, chỉ có `candidateId,code,frameFileId,point,version,sourceId`. Giữ missionId từ ngữ cảnh. W35 dùng đúng cặp sourceId/frameFileId. Hợp đồng W12 không trả legId, phiên bản clip, mốc khung hình, vùng khoanh hoặc geometryVersion từng frame. Có nguồn riêng `ai-videos` theo dataset và `ai-jobs/{jobId}/detections` nhưng chưa có khóa tham chiếu được công bố để nối an toàn một dòng W12 với clip/khung đó. Khi thiếu, hiện ảnh/điểm có thật và không vẽ vùng khoanh hoặc nhảy clip theo suy đoán. Nếu cần chạy duyệt cùng trình phát theo frame, BE cần công bố tham chiếu nguồn.
- W13 dùng If-Match từ `item.version` bọc nháy, payload CONFIRM với classification, LINK với targetDefectId đúng phạm vi, DISMISS theo source. W12/W13 `source_not_ready` thì giữ trạng thái chờ nguồn. Làm mới W12, W14 và W16 sau quyết định. Dùng W35 cho ảnh dự án, W41 cho ảnh Reporter trước điều phối, M06 cho ảnh ở sự cố Crew. Bảo vệ URL và dữ liệu ảnh khỏi cache/public access.

## 8. Trả lời yêu cầu sắp xếp và giới hạn nhập

Hiện tại các danh sách nghiệp vụ dưới đây dùng thứ tự cố định. FE giữ thứ tự server qua các trang. Có thể lọc trực quan trong danh sách đã tải nếu báo rõ phạm vi. Thứ tự ưu tiên toàn dự án hoặc xuyên nhiệm vụ là phần BE cần hợp đồng riêng nếu làm tiếp.

| Danh sách | Thứ tự và bộ lọc đã có | Cách ráp hiện tại |
|---|---|---|
| W17 Điều phối | task ID tăng, cursor; routeId, crewId tùy chọn bên trong tuyến | Chọn tuyến rồi lọc người. Tô trễ từ dữ liệu BE. Lịch tổng hợp theo nhiều tuyến chưa có nguồn hợp nhất. |
| W22 Kết quả hiện trường | result ID tăng, cursor; taskId | Mở từ nhiệm vụ, giữ nhóm loại kết quả và quyền `canReview`. Chưa có queue theo mốc nộp xuyên task. |
| W14 Kho lỗi | defect ID tăng, cursor; routeId | Giữ đúng kết quả server và metadata chọn; không xếp toàn tuyến theo severity/lý trình từ một trang. |
| W37/W10 Xác minh | W37 point ID tăng và cursor theo dự án, nguồn điểm đang xử lý của Case OPEN/AWAITING_EVIDENCE. W10 chi tiết, không phân trang theo Case | Mở Case khi chọn điểm. W37 có thể chứa điểm đã sẵn sàng nhưng Case vẫn mở. Không đếm danh sách này là lịch sử toàn dự án. |
| W24/W26/W29 | W24 plan revision ID tăng, cursor theo dự án. W26/29 là chi tiết. W29 có vòng và các dòng theo vòng/defect | Tách thẻ ngày trình, hạn giao và giờ nộp khi API có dữ liệu. Hàng chờ nghiệm thu toàn dự án theo ngày chưa có hợp đồng. |
| W38 Chuyến bay | mission ID tăng, cursor theo dự án; W33 chi tiết | Mở cảnh báo GPS/độ phủ từ hồ sơ. Không tạo hạn cho chuyến thiếu trường thời hạn. |
| W12 Duyệt AI | candidate ID tăng, cursor và missionId | W12 chỉ hàng chờ của mission. Không suy timestamp frame từ ID hoặc gom thứ tự nhiều mission. |
| Dự án, tuyến, nhân sự | API riêng theo phạm vi. W39 sections theo lý trình. R4 ứng viên và danh sách thành viên theo ID ở truy vấn server | Dùng tìm kiếm/vai trò/trạng thái trên ListProjectMembers theo hợp đồng. Sắp tên toàn danh sách chỉ khi đã tải toàn bộ tập được phép. |
| Báo cáo, timeline, thông báo | `reports/items` theo metric và bộ lọc của chỉ số. Timeline theo aggregate, code đọc theo thời điểm tăng rồi ID. Thông báo cá nhân theo thời điểm giảm rồi ID | Mở đúng aggregateType/aggregateId hoặc projectId. Không suy nhật ký toàn dự án từ lịch sử của một mục. |
| Đồng bộ, lưu trữ, thử nghiệm AI | W18/M08 và W33 cho tiến độ từng nhiệm vụ/chuyến. Dữ liệu AI phụ lấy theo dataset/job. Chưa xác minh queue toàn dự án, catalog lưu trữ hay danh sách thử nghiệm toàn cục trong hợp đồng này | Hiện tab theo nguồn thực có và trạng thái khả dụng. Không suy dữ liệu đang nằm trên máy Crew từ backend. |

- Không gửi `sortBy` hoặc `sortDirection` cho các W ở bảng trên. Nếu sau này BE bổ sung, cần cố định bộ khóa, phụ khóa ID, cách xếp mốc trống, filter liên quan, cursor gắn với order và hành vi khi dữ liệu thay đổi. Bài QA dùng `limit=2`, ít nhất 5 dòng, mốc trùng/thiếu và một dự án ngoài quyền.
- **Đã đối chiếu code**: W34 reason 1–1.000 sau trim; W43 và W44 reason bắt buộc, tối đa 2.000; W45 summary bắt buộc, tối đa 1.000 sau trim. W25 phương án từng dòng tối đa 2.000 và cần xác nhận khả thi. W27 lý do RETURN cần nội dung, tối đa 2.000, PASS gửi null. W30 lý do theo hành động, tối đa 2.000. W11 reason bắt buộc và tối đa 1.000 sau trim từ cùng Case workflow. W23 reason tối đa 2.000 sau trim, bắt buộc với VERIFY_AGAIN và TO_NORMAL. W42 reason 1–500 sau trim. W13 reason 1–1.000 sau trim. W21 gửi contactConfirmed, không có trường lý do. Với bộ lọc search, GeoJSON, bề rộng và policy, dùng ràng buộc riêng trên schema/validator đã xác nhận ở bảng API và Swagger đích. Khi UI chưa biết trần, giữ input và hiện validation của đúng API. BE so hạn với đồng hồ server.
- Nguồn thứ tự: `CrewRead.cs`, `CrewReview.cs`, `DefectWorkflowRepository.cs`, `RoutingMapRepository.Verification.cs`, `NormalPlans.cs`, `NormalExecution.cs`, `DroneMissionRepository.cs`, `CandidateDecisionRepository.Ai.cs`, `WebCoordinationRepository.cs`, `ReportingRepository.cs` và `H6ProtectedNotificationRepository.cs`. Nguồn quyền cookie: `WebAuthController` và `WebCookieConfiguration`.

### Phân trang và giới hạn nhập đã xác minh

- Danh sách dự án đi theo `createdAt` tăng rồi ID tăng. Thành viên và liên hệ theo ID thành viên tăng. Ứng viên theo userId tăng. Tìm dự án và nhân sự tối đa 255 ký tự, limit từ 1 đến 100. Đặt lại STT, cursor và cache khi đổi bộ lọc.
- Ví dụ W17 trên tập cố định gồm năm ID theo thứ tự BE là A, B, C, D, E. Trang 1 gửi `?routeId=R&limit=2` nhận A,B và nextCursor K1. Trang 2 giữ nguyên tham số, thêm `&cursor=K1` đã URL-encode, nhận C,D và K2. Trang cuối với K2 có E. Các chữ là bí danh QA. Áp dụng cùng cách cho API có cursor theo bộ lọc của từng dòng trong bảng. Hạn trống hoặc trùng không ảnh hưởng các danh sách sắp theo ID. Giữ thứ tự server, kể cả khi UUID hiển thị có thứ tự chữ khác.
- Khi có thay đổi giữa hai trang, FE gộp theo ID, báo có dữ liệu mới và tải lại từ đầu sau khi ghi. Cursor không bảo đảm một snapshot xuyên nhiều lần đọc. Các thứ tự ưu tiên, đưa ngày trống xuống cuối và đảo chiều trong PM-SAP-XEP-BE là đề xuất. Giữ nút sắp toàn tập ẩn đến khi có hợp đồng.
- Bề rộng mỗi đoạn phải hữu hạn, lớn hơn 0 và tối đa bằng `surveyWidthMeters`. Khoảng chạy từ 0 đến hết chiều dài, liên tục và không chồng lấn. Dữ liệu GeoJSON chưa có trần dung lượng chung được xác nhận cho mọi đường nhập. Dùng schema của endpoint, khi 413 giữ nháp, báo dung lượng và cho chọn lại tệp. Hạn tạo/giao so với giờ BE. Khi đã nhận và nộp trễ, giữ luồng đồng bộ và hiển thị cờ trễ.

## 9. Bảng API đợt 06

Tất cả đường dẫn ở bảng sau có tiền tố `/api/v1`. `P` = `/projects/{projectId}`, `C` = `/cases/{caseId}`. Cột header chỉ ghi hai header nghiệp vụ ngoài xác thực/CSRF. Dấu ? sau tên trường chỉ trường tùy chọn trong schema. Trường trong bảng là tra cứu ở mức DTO, các kiểu lồng nhau đọc OpenAPI tương ứng trước khi sinh client. Các hàng W14/W18/W19/W20/W22/W23, W32 và W39 đọc cùng phần cập nhật ở trên.


### Dự án và nhân sự

| ID · Vai trò | HTTP | Query · Header | Body → phản hồi chính |
|---|---|---|---|
| `ListProjectOverviews` · PM/Supervisor | `GET /projects/overviews` | `ids` | 200 mảng [`projectId`?, `name`?, `locality`?, `engineeringUtmSrid`?, `routes`?, `totalLengthMeters`?, `lengthAvailability`?, `warranties`?, `openDefects`?, `version`?] |
| `ListProjectRoutes` · PM/Sup | `GET P/routes` | `cursor`, `limit` 1–100 | 200 `items`, `nextCursor` |
| `ListProjectMembers` · PM/Supervisor | `GET P/members` | `search`, `role`, `status`, `includeHistory`, `limit` 1–100, `cursor` | 200 `items`?, `nextCursor`?, `asOf`? |
| `ListProjectMemberContacts` · PM/Supervisor | `GET P/member-contacts` | `limit` 1–100, `cursor` | 200 `items`?, `nextCursor`? |
| `ListEligibleProjectMembers` · PM | `GET P/members/eligible` | `search`, `role`, `limit` 1–100, `cursor` | 200 `items`?, `nextCursor`?, `asOf`? |
| `W39` · PM/Supervisor | `GET P/routes/{routeId}` | — | 200 `routeId`, `geometryVersion`, `centerline`, `sections`, `warrantyEndsAt`, `requiredStrips`? |
| `W40` · PM | `GET P/assignees` | `routeId`, `role`, `cursor`, `limit` 1–100 | 200 `items`, `nextCursor` |

### Chính sách

| ID · Vai trò | HTTP | Query · Header | Body → phản hồi chính |
|---|---|---|---|
| `W01` · PM/Supervisor | `GET /catalog/defect-types` | — | 200 mảng [`code`?, `name`?] |
| `W02` · PM | `GET P/fast-track-policies/current` | — | 200 `projectId`, `ready`, `missingCodes`, `current`, `version`, `latestDraftId`, `headRevisionId`, `editLocked`, `lockReason` |
| `W03` · PM | `POST P/fast-track-policies/drafts` | — · Idempotency-Key | `baseRevisionId`, `rules`, `methods`, `validUntil`? → 201 `draftId`, `version`, `missingCodes` |
| `W04` · PM | `GET P/fast-track-policies/drafts/{draftId}` | — | 200 `draftId`, `baseRevisionId`, `rules`, `methods`, `version`, `validUntil` |
| `W05` · PM | `POST P/fast-track-policies/drafts/{draftId}/publish` | — · Idempotency-Key, If-Match | `baseRevisionId`, `reason` → 201 `revisionId`, `revisionNo`, `effectiveAt`, `version` |
| `W06` · PM/Supervisor | `GET P/fast-track-policies/revisions/{revisionId}` | — | 200 `revisionId`, `revisionNo`, `effectiveAt`, `rules`, `methods`, `validUntil` |

### Reporter và xác minh

| ID · Vai trò | HTTP | Query · Header | Body → phản hồi chính |
|---|---|---|---|
| `W36` · Supervisor | `GET /routing-inbox` | `cursor`, `limit` 1–100 | 200 `items`, `nextCursor` |
| `W07` · Supervisor | `GET C/routing` | `reportId` | 200 `reportId`, `caseId`, `point`, `version`, `photoFileIds`, `candidates`, `sourceId`, `evaluationVersion` |
| `W08` · Supervisor | `POST C/route` | — · Idempotency-Key, If-Match | `reportId`, `projectId`, `routeId`, `evaluationVersion` → 200 `caseId`, `state`, `version` |
| `W09` · Supervisor | `POST C/supplement-requests` | — · Idempotency-Key, If-Match | `reportId`, `reasonCode`, `message` → 201 `requestId`, `reportId`, `state`, `version` |
| `W41` · Supervisor | `GET C/reports/{reportId}/files/{fileId}` | — | 200 `contentUrl`, `expiresAt`, `mediaType` |
| `W37` · PM | `GET P/verification-inbox` | `cursor`, `limit` 1–100 | 200 `items`, `nextCursor` |
| `W10` · PM | `GET C/verification` | — | 200 `caseId`, `projectId`, `routeId`, `version`, `ready`, `readyPoints`, `totalPoints`, `reports`, `suggestedOutcome`, `defectIds`, `evidenceIds` |
| `W11` · PM | `POST C/conclusions` | — · Idempotency-Key, If-Match | `outcome`?, `defectIds`?, `evidenceIds`?, `reason`? → 200 `id`?, `projectId`?, `status`?, `version`?, `reportIds`?, `defectIds`?, `verificationMethod`?, `warrantyRouting`?, `conclusion`?, `createdAt`?, `routingDisposition`?, `routingSource`? |
| `W46` · PM | `GET C` | — | 200 `id`, `projectId`, `status`, `version`, `reportIds`, `defectIds`, `verificationMethod`, `warrantyRouting`, `createdAt`, `conclusion`?, `routingDisposition`?, `routingSource`? |
| `W45` · PM | `POST C/publications` | — · If-Match, Idempotency-Key | `reportIds`, `defectIds`, `evidenceIds`, `summary`, `repairProgressStatus` → 201 `id`, `caseId`, `status`, `version` |

### AI, kho và bằng chứng

| ID · Vai trò | HTTP | Query · Header | Body → phản hồi chính |
|---|---|---|---|
| `W12` · PM | `GET P/ai-candidates` | `missionId`, `cursor`, `limit` 1–100 | 200 `items`, `nextCursor` |
| `W13` · PM | `POST P/ai-candidates/{candidateId}/decision` | — · Idempotency-Key, If-Match | `decision`, `targetDefectId`, `reason`, `classification`? → 200 `candidateId`, `defectId`, `sourceId`, `version`, `severity` |
| `W14` · PM/Sup | `GET P/defects/worklist` | `routeId`, `cursor`, `limit` 1–100 | 200 `items`, `version`, `nextCursor` |
| `W15` · PM | `POST P/routes/{routeId}/source-decisions` | — · Idempotency-Key, If-Match | `action`, `sourceIds`, `targetDefectId`, `reason`, `evidenceFileIds`, `classification`? → 200 `defectId`, `affectedReportIds`, `version` |
| `W16` · PM/Supervisor | `GET P/routes/{routeId}/density` | `from`, `to` | 200 `distinctCount`, `points` |
| `W35` · PM/Supervisor | `GET P/evidence/{fileId}` | `sourceId` | 200 `contentUrl`, `expiresAt`, `mediaType` |
| `W44` · PM | `POST P/repair-packages/{packageId}/recurrences` | — · Idempotency-Key, If-Match | `previousDefectId`, `newDefectId`, `reason` → 200 `newDefectId`, `previousDefectId`, `packageId`, `priorAttemptId`, `linkedAt`, `actorId` |

### Crew và hậu kiểm

| ID · Vai trò | HTTP | Query · Header | Body → phản hồi chính |
|---|---|---|---|
| `W17` · PM/Supervisor | `GET P/crew-tasks` | `routeId`, `cursor`, `limit` 1–100, `crewId` | 200 `items`, `heldByTaskId`, `nextCursor` |
| `W18` · PM/Sup/Crew | `GET P/crew-tasks/{taskId}` | — | 200 `taskId`, `projectId`, `routeId`, `kind`, `state`, `assignmentId`, `crewId`, `revisionId`, `assignedAt`, `endsAt`, `transferCount`, `version`, `actions`, … |
| `W19` · PM | `POST P/crew-tasks` | — · Idempotency-Key | `kind`, `routeId`, `defectIds`, `verificationTargets`, `endsAt` → 201 `taskId`, `state`, `version` |
| `W20` · PM | `POST P/crew-tasks/{taskId}/assign` | — · Idempotency-Key, If-Match | `crewId`, `expectedRevisionId` → 200 `taskId`, `projectId`, `routeId`, `kind`, `state`, `assignmentId`, `crewId`, `revisionId`, `assignedAt`, `endsAt`, `transferCount`, `version`, `actions` |
| `W21` · PM | `POST P/crew-tasks/{taskId}/reassign` | — · Idempotency-Key, If-Match | `newCrewId`, `contactConfirmed` → 200 `taskId`, `projectId`, `routeId`, `kind`, `state`, `assignmentId`, `crewId`, `revisionId`, `assignedAt`, `endsAt`, `transferCount`, `version`, `actions` |
| `W42` · PM | `POST P/crew-tasks/{taskId}/deadline` | — · Idempotency-Key, If-Match | `endsAt`, `reason` → 200 `taskId`, `endsAt`, `previousEndsAt`, `transferCount`, `revisionId`, `routeReleased`, `version` |
| `W22` · PM/Sup | `GET P/results` | `taskId`, `cursor`, `limit` 1–100 | 200 `items`, `normalReviewReady`, `nextCursor` |
| `W23` · PM | `POST P/results/{resultId}/review` | — · Idempotency-Key, If-Match | `decision`, `reason`, `severity`? → 200 `resultId`, `state`, `defectId`, `version`, `severity`, `sourceResultId`?, `pointId`? |
| `W18IncidentRequestVerification` · PM | `POST P/crew-tasks/{taskId}/incidents/{incidentId}/request-verification` | — · If-Match, Idempotency-Key | `reason` → 200 `incidentId`, `clientResultId`, `defectId`, `localDefectId`, `verificationTargetId`, `code`, `state`, `reason`, `rejectionCode`, `decision`, `beforeLockProven`, `verificationAttemptId`, `requestedAt`, … |
| `W18IncidentConclude` · PM | `POST P/crew-tasks/{taskId}/incidents/{incidentId}/conclude` | — · If-Match, Idempotency-Key | `decision`, `reason`, `severity`? → 200 `incidentId`, `clientResultId`, `defectId`, `localDefectId`, `verificationTargetId`, `code`, `state`, `reason`, `rejectionCode`, `decision`, `beforeLockProven`, `verificationAttemptId`, `requestedAt`, … |
| `M06` · PM (xem sự cố) | `GET P/crew-tasks/{taskId}/evidence/{fileId}` | — | 200 `contentUrl`, `expiresAt`, `mediaType`, `checksumSha256` |
| `CrewTaskEvidenceContent` · PM (xem sự cố) | `GET P/crew-tasks/{taskId}/evidence/{fileId}/content` | `proof` | 200 nội dung tệp |

### Sửa chữa

| ID · Vai trò | HTTP | Query · Header | Body → phản hồi chính |
|---|---|---|---|
| `W24` · PM/Supervisor | `GET P/repair-packages/submissions` | `cursor`, `limit` 1–100 | 200 `items`, `nextCursor` |
| `W25` · PM | `POST P/repair-packages/submissions` | — · Idempotency-Key | `routeId`, `items`, `fastTrackResultIds`, `previousRevisionId`? → 201 `routeId`, `items`, `fastTrackResultIds`, `packageId`, `planRevisionId`, `state`, `version`, `kind` |
| `W26` · PM/Supervisor | `GET P/repair-packages/{packageId}` | — | 200 `routeId`, `items`, `fastTrackResultIds`, `packageId`, `planRevisionId`, `state`, `version`, `defects`, `fastTrackSummary`, `comments`, `evidenceRefs`, `withdrawal`, `kind`, … |
| `W27` · Supervisor | `POST P/repair-packages/{packageId}/decision` | — · Idempotency-Key, If-Match | `planRevisionId`, `items` → 200 `packageId`, `planRevisionId`, `state`, `version` |
| `W28` · PM | `POST P/repair-packages/{packageId}/dispatch` | — · Idempotency-Key, If-Match | `planRevisionId`, `crewId`, `expectedRevisionId`, `endsAt` → 201 `taskId`, `projectId`, `routeId`, `kind`, `state`, `assignmentId`, `crewId`, `revisionId`, `assignedAt`, `endsAt`, `transferCount`, `version`, `actions`, `packageId` |
| `W29` · PM/Supervisor | `GET P/repair-packages/{packageId}/execution` | — | 200 `taskId`, `packageId`, `round`, `submittedCount`, `total`, `normalReviewReady`, `rows`, `version`, `evidenceRefs`, `nextEndsAt`, `routeReleased`, `timing`, `planRevisionId`, … |
| `W30` · PM | `POST P/repair-packages/{packageId}/attempts/{attemptId}/review` | — · Idempotency-Key, If-Match | `decision`, `reason`?, `nextEndsAt`? → 200 `attemptId`, `state`, `round`, `version`, `nextEndsAt`, `routeReleased`, `sourceResultId`?, `pointId`?, `packageVersion`, `nextRound` |
| `W31` · Supervisor | `POST P/repair-packages/{packageId}/final-confirmation` | — · Idempotency-Key, If-Match | `planRevisionId`, `round`? → 200 `packageId`, `state`, `routeReleased`, `version`, `taskId`, `round`, `closedAt`, `closedBy` / `packageId`, `state`, `routeReleased`, `version`, `closedAt`, `closedBy`, `kind` |
| `W43` · PM | `POST P/repair-packages/{packageId}/withdraw` | — · Idempotency-Key, If-Match | `planRevisionId`, `reason` → 200 `packageId`, `planRevisionId`, `state`, `version` |

### Drone

| ID · Vai trò | HTTP | Query · Header | Body → phản hồi chính |
|---|---|---|---|
| `W32` · PM | `POST P/drone-missions` | — · Idempotency-Key | `routeId`, `operatorId`, `geometryVersion`, `legs`, `verificationTargets` + `planMode` cho B6 mới → 201 `missionId`, `routeId`, `legs`, `state`, `version` |
| `W38` · PM | `GET P/drone-missions` | `cursor`, `limit` 1–100 | 200 `items`, `nextCursor` |
| `W33` · PM | `GET P/drone-missions/{missionId}` | — | 200 `missionId`, `routeId`, `legs`, `state`, `version`, `coverage`, `missingLegIds`, `aiState`, `missingIntervals`, `complete`?, `roadCoveredM`?, `roadWidthCoveredM`?, `clips`?, `pendingStripReviews`? |
| `W34` · PM | `POST P/drone-missions/{missionId}/supplements` | — · Idempotency-Key, If-Match | `legIds`, `reason` → 200 `missionId`, `requestedLegIds`, `version`, `supplementLegs`? |
| `confirmDroneStrips` · PM | `POST P/drone-missions/{missionId}/strip-confirmations` | — · Idempotency-Key, If-Match | `reviewIds` → 200 `missionId`, `confirmedReviewIds`, `complete`, `version` |
## 10. API phụ và các thay đổi sau đợt 06

Các thao tác dưới đây bổ sung vào bảng. Với API hình học, dự án, báo cáo và danh mục thiết bị ngoài bộ YAML đợt 06, lấy DTO nguyên bản từ Swagger của build đích. Dùng tên màn hình dưới đây làm nhóm. Mọi đường dẫn tiếp tục dùng tiền tố `/api/v1`; `P` là `/projects/{projectId}`.

| Cụm | API | Nối màn hình |
|---|---|---|
| Khởi tạo dự án | `GET /projects?search=&status=&cursor=&limit=`, `POST /projects`, `PUT P`, `GET/PUT P/primary-project-manager` | Danh sách dự án theo quyền. Các lệnh thiết lập dự án và chuyển PM dùng quyền ghi của build. Sau ghi đọc lại project/work package và roster trước điều phối. |
| Bảo hành và đoạn đường | `GET P/work-package`, `POST P/warranties`, `POST P/road-sections`, `POST P/road-sections/{roadSectionId}/versions` | Đọc manifest và phiên bản. Bảo hành và đoạn là nguồn đầu vào; khi lưu lấy Location/ETag được trả, rồi mở readiness hình học. |
| Hệ tọa độ và hệ tuyến | `GET/POST P/crs-profiles`, `GET P/crs-profiles/{profileId}`, `GET/POST P/route-systems` | PM kiểm nguồn ứng viên, lấy profile và route-system ID từ phản hồi. Các mã này phục vụ hình học, khác `routeId` Crew. |
| Nháp, xem trước và trình hình học | `POST P/road-sections/{roadSectionId}/geometry-drafts`, `GET/PUT P/road-geometry-drafts/{draftId}`, `GET …/{draftId}/readiness`, `POST …/{draftId}/preview`, `POST …/{draftId}/submit` | Giữ draftId, ETag và bản preview. Sau Submit mở hồ sơ đã trình và hiện lý do trả nếu có. Với lệnh ghi an toàn gửi Idempotency-Key, lệnh theo phiên gửi If-Match phù hợp với Swagger. |
| Sup duyệt hình học | `GET P/road-geometry-submission`, `POST P/road-geometry-drafts/{draftId}/confirm`, `POST P/road-geometry-drafts/{draftId}/reject` | Dùng đúng bản trình, review ảnh/bản đồ và lý do khi trả. Sau xử lý tải lại submission, phiên bản đoạn và trạng thái PM. |
| Phân đoạn | `GET P/road-sections/{roadSectionId}/versions/{routeVersionId}/geometry`; `GET/POST …/segment-sets`, `POST …/segment-sets/preview`, `GET/PUT …/segment-sets/{setId}`, `POST …/segment-sets/{setId}/publish`, `GET P/geometry-package?routeVersionId=…&segmentSetId=…` | PM đọc hình học đã xác nhận, xem trước/lập tập đoạn rồi publish. Lấy segmentSetId từ phản hồi. Đọc ListProjectRoutes sau publish. |
| `ListRouteCandidates` | `GET P/route-candidates` | PM đọc danh sách ứng viên có cursor khi thiếu tuyến; xem nguồn bề rộng, cảnh báo, đầu cuối và routeIds đang dùng. |
| `CreateProjectRoute` | `POST P/routes` | PM gửi `{sections:[{roadSectionId,roadSectionVersionId,segmentSetId,reverseSection}]}`. Idempotency-Key. 201 trả routeId, geometryVersion, ETag và Location. |
| `ReplaceProjectRoute` | `PUT P/routes/{routeId}` | PM gửi cùng body, Idempotency-Key và If-Match W39. 200 giữ routeId. Sau 409/412 giữ nháp và đọc lại W39/ứng viên. |
| Nhân sự dự án | `POST P/members`, `GET /users?search=&role=&status=&limit=&cursor=` | PM thêm `{userId}` từ ListEligibleProjectMembers và Idempotency-Key. Danh bạ chỉ hiển thị theo quyền Swagger. Sau ghi đọc members và tương ứng W40. |
| Hồ sơ Case phụ | `GET /cases?projectId=&status=&pageSize=&cursor=`, `POST C/report-links`, `POST C/report-splits` | Danh sách Case theo quyền ngoài W36/W37. Link dùng `reportIds,sourceCaseVersions,reason`; split dùng `reportIds,reason`. Chỉ bật cho vai trò và trạng thái được BE cho phép, dùng ETag Case và Idempotency-Key. Sau thao tác đọc lại các Case liên quan, W10 và W46. |
| Danh mục Drone | `GET/POST /drones`, `GET /drones/{droneId}` | Màn thiết bị theo quyền, dùng mã Drone thật. PM dùng W40 để chọn Operator; Operator dùng M32 để chọn Drone lúc nhận chuyến. Khi thiếu Drone yêu cầu chuẩn bị dữ liệu QA hợp lệ. |
| AI phụ | `GET P/ai-videos?datasetId=…&offset=…&limit=…`, `GET P/ai-videos/{workId}/telemetry`, `GET P/ai-jobs/{jobId}/detections?offset=…&limit=…` | Cho màn đọc theo dataset/work/job nếu hợp đồng có dữ liệu. Tách kiểm tra từ workflow W12/W13. |
| Báo cáo | `GET P/reports/summary`, `GET P/reports/items`, `GET P/reports/timeline` | Summary/items lọc from/to, routeVersionId, segmentSetId, segmentIds nếu dùng. Items có metric, pageSize, cursor. Timeline bắt buộc aggregateType/aggregateId, có from/to, pageSize, cursor. |
| Thông báo | `GET /notifications`, `GET /notifications/{notificationId}`, `POST /notifications/{notificationId}/read` | Danh sách cá nhân có limit/cursor. Mở hồ sơ theo reference đã được cấp, cập nhật trạng thái đọc với đúng phiên. |
| Export theo build | `POST P/exports`, `GET P/exports/{exportId}`, `GET …/{exportId}/manifest`, `GET …/{exportId}/content` | Kiểm kiểu xác thực/ quyền endpoint ở môi trường. Gửi Idempotency-Key và body theo loại export, dùng exportId nhận từ 202. Chỉ tải content khi job sẵn sàng. |

### Thứ tự nối UI

1. Client auth + HTTP errors, project context, members và W39. Dựng các màn đọc có duy trì filter và đường quay lại.
2. Supervisor routing, PM verification và kho lỗi. Dùng Report ID cho thẻ người báo, Case ID cho màn quyết định.
3. Chính sách, giao Crew, hậu kiểm từng dòng và gói NORMAL. Bật PM11 với build/schema tương ứng và giữ mock cho các môi trường cũ.
4. Chuyến bay, xác nhận độ phủ, ảnh AI, báo cáo. Kiểm quyền ảnh và kết quả liên vai trò trước khi nghiệm thu UI.
