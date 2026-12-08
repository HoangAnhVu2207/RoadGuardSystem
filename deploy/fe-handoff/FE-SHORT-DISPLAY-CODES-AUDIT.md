# Bàn giao FE Web: rút gọn mã hiển thị, giữ nguyên ID gọi API

Ngày rà soát: 09/12/2026.

**Phạm vi đã chốt:** BE rà soát và gửi hướng dẫn; **team FE tự sửa giao diện**. Tài liệu này không phải biên bản đã sửa UI. Không có thay đổi mã nguồn FE/BE, migration hoặc runtime server trong bàn giao này.

## 1. Nguồn đối chiếu và kết luận

- `CURRENT_VERIFIED` — Đọc mã FE `main` tại `39f8ec87b46c5bc1cb57cdd693445879765c8f21`, repository `tungnvse182691/FE_Drone_Web`.
- `CURRENT_VERIFIED` — Đọc mã BE tại `a4cc742265e2dee10f49fee3ddf154b123e512e3`, repository `HoangAnhVu2207/RoadGuardSystem`.
- `TARGET_CONFIRMED` — Chủ dự án yêu cầu chỉ báo lại cho team FE sửa; không trực tiếp triển khai FE.
- `PROPOSED` — Các thay đổi hiển thị ở mục 3 cần team FE thực hiện và kiểm thử.
- `UNKNOWN` — Chưa kiểm tra giao diện hoặc API trên runtime server trong lượt rà soát này.

**BE chưa cần đổi contract để xử lý các vị trí hiển thị UUID dài dưới đây.** FE có thể rút gọn nhãn bằng dữ liệu hiện có. Những mã rút gọn này chỉ phục vụ hiển thị, không phải mã nghiệp vụ duy nhất do server cấp.

BE hiện sinh `taskCode` dạng `FIELD-<32 ký tự hex>` hoặc `REPAIR-<32 ký tự hex>` tại `FieldInspectionWorkflowRepository.Business.cs:137` và `RepairWorkflowRepository.Producing.cs:633`. Phần GUID trong mã này được sinh riêng với `task.Id`; không lấy ID khác để thay thế mã đã có.

Các DTO khảo sát, AI job, defect và gói/item sửa chữa được kiểm tra vẫn dùng GUID; không được giả định chúng đều có `taskCode`, `jobCode`, `defectCode` hoặc `packageCode` riêng.

## 2. Quy tắc team FE áp dụng

1. Ưu tiên mã nghiệp vụ hoặc tên đã có trong API. Dự án dùng `projectCode · tên dự án` khi response có các trường này.
2. Với `FIELD-<32hex>` và `REPAIR-<32hex>`, rút gọn phần hex khi hiển thị, ví dụ `FIELD-0012ABCD`, `REPAIR-0012ABCD`. Giữ nguyên mã đầy đủ trong dữ liệu.
3. Khi chỉ có UUID, dùng nhãn ngắn nhất quán như `DEF-0012ABCD`, `JOB-0012ABCD`, `PKG-0012ABCD`, `ITEM-0012ABCD`. Prefix chỉ là nhãn UI, không phải trường mới từ BE.
4. Không cắt tùy ý tên dự án, nội dung thông báo hoặc mã nghiệp vụ không theo dạng UUID. Giữ phân biệt trạng thái chưa được server cung cấp mã với mã rỗng.
5. Giữ nguyên UUID/mã đầy đủ trong URL, payload, state, query key, React key, liên kết điều hướng và thao tác sao chép ID. Tooltip, nút sao chép hoặc phần chi tiết kỹ thuật phải cho phép lấy giá trị đầy đủ.
6. Tiền tố 8 ký tự có thể trùng. Trong cùng danh sách/ngữ cảnh, tăng độ dài hoặc hiện mã đầy đủ khi trùng; không dùng mã ngắn làm khóa nhận diện.
7. Không mặc định API hỗ trợ tìm kiếm bằng mọi mã ngắn tự tạo. Giữ contract tìm kiếm hiện hành; lookup theo ID vẫn truyền ID đầy đủ.

## 3. Danh sách việc gửi team FE

Các đường dẫn dưới đây thuộc repository FE, tại SHA nêu ở mục 1. Số dòng có thể thay đổi ở commit mới hơn.

| Ưu tiên | Vị trí đã thấy trong source | Việc team FE cần làm |
| --- | --- | --- |
| 1 | `src/api/services/fieldTaskService.ts:106` — `fieldTaskCodeLabel()` trả nguyên mã dài | Chuẩn hóa nhãn hiển thị FIELD/REPAIR trong helper dùng chung. Không thay `taskCode` trong mapping response. Rà các nơi dùng helper: `FieldTaskReadDetails`, `MeasurementsTab`, `ProposalSourcePanel`; giữ tooltip mã đầy đủ. |
| 1 | `src/pages/(pm)/repair-proposals/RepairSubmissionDetails.tsx:144` | Tiêu đề nhiệm vụ liên kết đang in trực tiếp `task.data.taskCode`; dùng nhãn ngắn. Giữ các ID đầy đủ trong phần mở rộng **Tham chiếu hồ sơ**. |
| 1 | `src/pages/(pm)/repair-proposals/RepairLateClaimsPanel.tsx:165`; `RepairLateClaimDetail.tsx:328` | Nhánh `taskCode || taskId` vẫn có thể hiện mã dài. Dùng cùng helper; các ID Crew, claim, submission, origin/actor ở phần đọc thông thường có thể chuyển thành tên/mã ngắn. Giữ ID/hash đầy đủ trong phần đối soát nguồn đã ký. |
| 1 | `src/pages/(pm)/fast-track/DispatchTable.tsx:49` | Nút **Xem nhiệm vụ** đang nối nguyên `fieldTaskCode`; rút gọn nhãn, giữ đối tượng/ID đầy đủ cho callback. |
| 2 | `src/pages/(pm)/AssignCrew.tsx:215` | Kết quả giao việc hiện `result.taskId` đầy đủ. Có thể rút gọn chữ nhìn thấy; nút sao chép vẫn phải sao chép ID đầy đủ và ghi rõ ý nghĩa. Không thay kết quả nghiệp vụ. |
| 2 | `src/pages/(pm)/ai-review/FieldObservationDetail.tsx:249–300` | Phần nhiệm vụ nguồn, Crew, grant và Fast Track đang có UUID đầy đủ. Ưu tiên tên/mã sẵn có, fallback mã ngắn. Bỏ việc vừa hiện `DEF-<8>` vừa lặp UUID đầy đủ trên cùng dòng; chuyển UUID vào tooltip/chi tiết. Giữ nguyên ID điều hướng và version. |
| 2 | `src/pages/(sup)/research/AiRunDetailPanel.tsx:48–50` | Các dòng Job/Lần thử/Kết quả đang hiện nguyên GUID. Dùng nhãn ngắn và cho sao chép/xem ID đầy đủ; giữ nguyên giá trị selector, manifest hash và version. |
| 2 | `src/pages/(pm)/notifications/NotificationsFeed.tsx:45`; `NotificationsHandoffHub.tsx:329`; `src/components/layout/NotificationBell.tsx:159` | Rút gọn badge/fallback lấy từ `taskCode`. Giữ tên dự án khi có; không thay thế UUID bằng cách sửa nội dung/title thông báo tùy ý. Giữ metadata đầy đủ để mở đúng nguồn. |
| 2 | `src/pages/(pm)/OfflineSyncResults.tsx:133–135` | Mã gói/nhiệm vụ/minh chứng trong phần hiển thị có thể dùng nhãn ngắn; giữ nguyên lookup GUID và dữ liệu đối soát offline. |

### Những phần không cần sửa thành mã ngắn bằng mọi giá

- `src/pages/(pm)/surveys/surveyTaskDisplayCodes.ts` đã rút gọn UUID, giữ mã không phải UUID và kiểm tra trùng không phân biệt hoa/thường. Khi trùng, helper trả ID đầy đủ. Giữ cơ chế này; không thay bằng `slice(0, 8)` ở mọi nơi.
- Các màn Survey đã dùng helper trên; phần Defect/Package/Item cũng có nhiều nhãn ngắn hiện hữu. Tái sử dụng cách hiển thị nhất quán thay vì tạo nhiều quy tắc khác nhau.
- Ô kỹ thuật **Mã job (GUID)** trong `SurveyDatasetPanel` vẫn nhập GUID đầy đủ.
- Các phần mở rộng ghi rõ GUID/checksum/receipt, tham chiếu hồ sơ và ID/hash nguồn đã ký cần giữ giá trị đầy đủ để truy vết.

## 4. Checklist nghiệm thu cho team FE

- [ ] Nhãn nhiệm vụ khảo sát, đo đạc, sửa chữa Normal và Fast Track dễ đọc; không còn UUID đầy đủ ở các vị trí thông thường đã liệt kê.
- [ ] Mã nghiệp vụ không phải UUID và tên người/dự án không bị cắt nhầm; dữ liệu null/rỗng hiển thị đúng ý nghĩa.
- [ ] UUID có số 0 đầu, chữ hoa/thường và hai ID trùng tiền tố không dẫn tới nhãn gây nhầm lẫn.
- [ ] So sánh Network trước/sau: API path, query và payload vẫn dùng ID/mã đầy đủ; không phát sinh yêu cầu BE nhận mã ngắn.
- [ ] Mở chi tiết, giao việc, xem nhiệm vụ con Fast Track, notification deep link và đọc kết quả offline vẫn trỏ đúng hồ sơ.
- [ ] Sao chép lấy được ID/mã đầy đủ; tooltip hoặc phần chi tiết kỹ thuật vẫn cho truy vết.
- [ ] Chạy TypeScript, bộ test hiện hành và build theo hướng dẫn repo FE; bổ sung kiểm tra helper cho null/rỗng, mã nghiệp vụ, UUID và trùng tiền tố khi cần.

**Trạng thái nghiệm thu:** chưa thực hiện; đây là checklist giao team FE. Việc chỉ đổi nhãn trên FE Web không bắt buộc sửa Mobile hoặc triển khai lại BE.

## 5. Các việc BE tách riêng từ `vali.md` — checkpoint trước sửa

`CURRENT_VERIFIED` ở mục này chỉ có nghĩa đã đọc code tại SHA BE nêu ở mục 1. Chưa sửa code, chạy negative HTTP hoặc xác minh server; báo cáo 27 endpoint QA là bằng chứng do Mobile cung cấp, không phải kết quả chạy của lượt này.

Sau checkpoint này, owner đã giao sửa BE trong gói riêng. Xem [spec và kết quả kiểm local](../../planning/development/BE-VALIDATION-VALI-20261209.md) và [bàn giao validation](BE-VALIDATION-VALI-20261209.md) để biết trạng thái mới; bảng dưới giữ bằng chứng audit ban đầu. Mục 1–4 vẫn là hướng dẫn để team FE tự sửa nhãn UI.

| Mục Mobile báo | Kết quả đối chiếu và việc BE nên làm |
| --- | --- |
| Giới hạn `reason` khi Crew từ chối nhiệm vụ | **Cần thống nhất.** Repository cho 2.000, nhưng Domain và cột DB chỉ cho 1.000. Domain đang chặn chuỗi quá 1.000; repository bắt `ArgumentException` và trả 400. Không được kết luận rằng chuỗi 2.000 đang lưu thành công. Hướng sửa nhỏ: kiểm tra sớm theo giới hạn 1.000 hiện hành, đối chiếu contract/caller và các thao tác dùng chung helper. |
| `offline/time-anchors`: `requestSentMonotonicMilliseconds` âm | **Cần chặn sớm.** Guard tạo anchor chưa kiểm tra số âm; giá trị có thể được đưa vào anchor/receipt. Evaluator phía sau đã trả `CONTRADICTORY / MONOTONIC_ORDER_INVALID`, không coi đó là thời gian hợp lệ. Nên từ chối giá trị âm khi cấp anchor, giữ nguyên ý nghĩa nullable hiện hành. |
| `POST /uploads`: Reporter sai role nhận 422 thay vì 403 | **Cần tách lỗi quyền khỏi lỗi dữ liệu.** `CreateCoreAsync` gộp role không được hỗ trợ vào `InvalidInput`, controller ánh xạ thành 422. Đường WebSession có guard riêng trả 403; phát hiện 422 áp dụng đường Bearer đi vào service. Nên trả `Forbidden` cho role không được hỗ trợ, vẫn giữ validation payload riêng. Đây là sai mã phản hồi, không phải Reporter được cấp quyền upload. |
| Field Discovery submissions: số đo và `capturedAt` | **Có khoảng trống cần bổ sung; phải bám quy tắc hiện có.** Validator đang kiểm tra text, GPS, KNOWN/UNKNOWN và value không âm, nhưng chưa đối chiếu type–dimension–unit, precision/cận trên như luồng đo đạc chuẩn; chưa kiểm tra `Evidence[].CapturedAt` tương lai. `ObservedAt` đã có kiểm tra thời gian và `DefectTypeCode` đã được tra danh mục active. Giữ khả năng nộp hồ sơ thiếu/UNKNOWN để PM xử lý; dữ liệu sai cấu trúc/đơn vị phải được phân biệt với hồ sơ chưa đủ điều kiện Fast Track. Ngưỡng thời gian chụp và độ lệch đồng hồ cần được xác định trước khi triển khai. |
| Notifications: JWT role không hợp lệ | **Chưa xác nhận lỗi HTTP runtime.** `MarkRead` gọi `FromDbCode` trực tiếp, nhưng JWT middleware đã parse role có bắt exception và reject token trước controller; WebSession cũng có guard tương ứng. Nên có regression test chứng minh token role sai nhận 401. Guard thêm ở controller là phòng vệ bổ sung, không phải bằng chứng hệ thống hiện trả 500. |

Nguồn code để BE xử lý:

- Mục 1: `FieldInspectionWorkflowRepository.Business.cs:72,114`; `FieldInspectionAssignment.cs:52,80`; `FieldInspectionAssignmentConfiguration.cs:32`; `FieldInspectionWorkflowRepository.cs:73`.
- Mục 2: `OfflineWorkflowRepository.TimeAnchors.cs:13–35`; `OfflineTimeAssessment.cs:55`.
- Mục 3: `UploadService.cs:71,405`; `UploadsController.cs:38–46` và `MapSession`.
- Mục 4: `FieldDiscoveryRepository.Submissions.cs:32–36,131–159`; đối chiếu `FieldInspectionWorkflowRepository.Intake.cs:103–123` và `GroundTruthMeasurement.CreateCaptured`. Chính sách Fast Track có kiểm eligibility riêng; không suy ra rằng mọi số đo sai đều được tự động cho thi công.
- Mục 5: `NotificationsController.cs:103`; `JwtBearerConfiguration.cs:50–64,154–166`; `WebCookieConfiguration.cs:94–105`.

### Kiểm thử BE cần có khi triển khai

- Reason: rỗng, trắng, 1.000, 1.001, 2.000 ký tự; không đổi trạng thái khi bị từ chối; replay/concurrency giữ nguyên.
- Time-anchor: âm, 0, dương và null theo contract; input bị từ chối không để lại anchor/receipt mới.
- Upload: Bearer/WebSession, Reporter/supported roles, payload hợp lệ/sai và scope sai; sai role không tạo upload/object-storage session.
- Field Discovery: type không hợp lệ, unit/dimension không khớp, số quá lớn/quá precision, KNOWN/UNKNOWN, thời gian chụp; hồ sơ chưa đủ vẫn về PM đúng luồng, không tự cấp Fast Track.
- Notifications: token thiếu/sai role và token hợp lệ trên danh sách/chi tiết/đánh dấu đã đọc; lỗi auth trả 401 và không thay đổi trạng thái đã đọc.

Tác động Mobile dự kiến nhỏ: đồng bộ giới hạn reason và hiển thị lỗi validation/status. Nếu Mobile đã gửi đúng dữ liệu thì không cần đổi form hoặc endpoint. Không bắt buộc bổ sung trường mới cho các hướng sửa trên; cần kiểm caller thực tế trước khi chốt tương thích.

Nếu sau này muốn **mã ngắn duy nhất được server lưu và cấp cho mọi client**, cần chốt riêng quy tắc sinh mã, phạm vi duy nhất, DTO, dữ liệu cũ và migration. Đây không phải yêu cầu bắt buộc để team FE thực hiện danh sách ở mục 3.
