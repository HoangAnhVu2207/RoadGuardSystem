# RC4 · Web PM 06 và kết quả cho Reporter

**Đã Implement trên nhánh anh.** Nền đối chiếu là `9cfadaa06eb9d9be4b5575a1d91d89b9259f0ea9`. Nguồn là phản hồi Web PM 06, quyết định của trưởng nhóm và hợp đồng R4 lần 2. [Kế hoạch và bằng chứng](../../docs/superpowers/plans/2026-12-16-web-pm-06.md). Phần phân tích trước Implement được giữ làm lịch sử.

## Constitution

1. Giới hạn quyền theo dự án, vai trò và chủ phản ánh. Một Report mới ghi một lỗi, GPS từ ảnh đầu, “Thêm lỗi phản ánh” tạo mã khác. Nhiều Report có thể cùng chỉ một lỗi thực tế. Không gộp bằng khoảng cách, số ảnh hoặc tên người dùng.
2. PM duyệt chuyên môn Fast Track (FT). Supervisor xác nhận đợt. NORMAL chỉ duyệt từng dòng khi vòng nộp đủ, giữ khóa tuyến đến xác nhận cuối. Không tạo công việc hiện trường hoặc ảnh giả để đáp ứng ràng buộc kỹ thuật.
3. Lưu vết người quyết định, thời điểm, bản trình có hiệu lực, kết quả được duyệt và nguồn ảnh. Chống xử lý lặp. Giữ nguyên lịch sử và các nghĩa vụ đã nghiệm thu.
4. FE chỉ đọc phạm vi được BE cấp. Ảnh gốc dùng cho kiểm toán tách khỏi bản có thể công khai. Không lấy thời điểm đồng bộ thiết bị làm quyết định nghiệm thu.
5. Ưu tiên thay đổi tương thích. Mọi chỉnh sửa DB phải có đường nâng cấp, kiểm tra ràng buộc trên SQL cô lập, kiểm soát quay lui. Không chạy thay đổi nào trên server hoặc DB QA dùng chung trong bước này.

## Specify và Clarify

**TARGET_CONFIRMED.** Reporter chỉ thấy Đang xử lý, Đã tiếp nhận, Bị từ chối, Đã sửa xong. Cho xem ảnh sau sửa đúng lỗi khi Supervisor xác nhận đợt. Không có Đang sửa. PM duyệt FT chưa đủ để công khai. Cho phép PM trình đợt chỉ có FT đã duyệt để Supervisor xác nhận đúng một lần. Không quay lại hiện trường.

**PROPOSED cho hai mốc đầu.** Gửi thành công → Đang xử lý. Supervisor điều phối vào dự án hợp lệ → Đã tiếp nhận. Chỉ quyết định bác phản ánh chính thức mới ra Bị từ chối. Yêu cầu bổ sung là thao tác M14 kèm lý do, không biến thành từ chối. Khi đã tiếp nhận, các bước nội bộ không đổi nhãn. Rà đường quyết định từ chối thực tế trước khi gắn mã.

| Đầu vào đợt | PM | Supervisor | Mốc Reporter |
|---|---|---|---|
| NORMAL | W25, sau duyệt giao W28, đợi M10, W30 từng dòng | W27 duyệt kế hoạch, W31 xác nhận cuối sau mọi dòng đạt | W31 thành công |
| Hỗn hợp | W25 gồm items NORMAL và fastTrackResultIds W23 đã đạt, chỉ giao nhóm NORMAL | W27 chỉ quyết định các dòng NORMAL, một dòng bị trả thì trả cả bản. W31 xác nhận đợt hiện hành | Cả hai nhóm cùng mốc W31, bỏ qua FT ngoài bản hiệu lực |
| Chỉ FT | W23 → chọn kết quả đã duyệt → W25 | Xem W26 và xác nhận một lần, đề xuất dùng W31 | Ngay sau xác nhận. Không W27, W28, vòng thi công, M10 hoặc W30 |
| Không có kết quả | Chặn trình | Không có việc | Giữ nguyên |

FT bị PM chuyển NORMAL đi bằng đúng mã lỗi trong phần NORMAL. Không được xuất hiện trong hai nhóm. Không có Report liên quan vẫn được nghiệm thu. Khảo sát, đo và sửa lấy 3–5 ảnh mỗi bộ, sửa khóa bộ trước rồi mới mở bộ sau. Chỉ dùng AFTER của lần sửa thực tế đạt. Khi vòng mới chỉ xác minh hiện trạng thì lần ngược lịch sử vòng tới lần sửa hợp lệ, loại ảnh trước, hiện trạng, vòng bị loại và ảnh khác nguồn. Xử lý hư hỏng tái phát bằng mã mới, giữ nguyên dữ liệu cũ.

### Nghiệm thu C7

R17 và R19 thuộc người 1, R18 thuộc người 2. P17, P18 cùng A (FT), P19 chỉ B (NORMAL). Sau W23 và W30, cả ba vẫn Đã tiếp nhận và chưa được cấp ảnh. Xác nhận bản gồm A+B cho R17 và R18 xem riêng bộ A, R19 bộ B. Nếu chỉ xác nhận A thì chỉ R17, R18 hoàn tất. Nếu chỉ B thì chỉ R19. Không để một người biết danh tính hay mã của người khác. Với Report cũ nhiều lỗi, đề xuất chờ đủ toàn bộ lỗi có hiệu lực của chính Report đó.

## Phân tích trước Implement (HISTORICAL)

### A. Đợt FT độc lập và đợt hỗn hợp

- `FieldInspectionWorkflowRepository.NormalPlans.cs` chặn items rỗng (422 plan_invalid), đang tạo phạm vi và neo theo NORMAL. ReadNormalFastTrackAsync lọc dự án, tuyến, FAST_TRACK và ACCEPTED. Dữ liệu lưu trong JSON của phiên bản. Chưa có ràng buộc duy nhất giữa các đợt cho từng kết quả FT. Cần kiểm cả lúc trình và lúc xác nhận.
- Đề xuất giữ W25, W26, W31, bổ sung kiểu đợt và quyền hành động ở W24/W26. Cả hai mảng W25 phải có mặt, ít nhất một không rỗng. Chỉ FT dùng items rỗng và ít nhất một kết quả. Kiểm đúng dự án, tuyến, mã lỗi, phiên bản nguồn, trạng thái PM, bộ ảnh được duyệt và chưa thuộc đợt hiệu lực khác. Cùng lỗi trùng hai nhóm phải bị từ chối. Chặn W27 với mảng rỗng để tránh duyệt nhầm do so sánh hai tập rỗng.
- `NormalRepairContracts.cs` đang bắt round, `FieldInspectionWorkflowRepository.NormalExecution.cs` tải task và round trước khi gọi `NormalClose.cs`. Phân nhánh theo dữ liệu gói đã đọc từ DB trước khi tải task. Giữ nguyên round bắt buộc nếu có NORMAL. FT độc lập gửi planRevisionId, If-Match và khóa chống lặp, không gửi round. W31 trả CLOSED, không có task và round, routeReleased=false. Không giả một vòng 0. W26 cung cấp trạng thái chờ và quyền xác nhận kể cả khi không có W29.
- `planning/development/RC4-BE-B5.schema.sql` dòng 18–21 bắt CLOSED có TaskId. Đề xuất thêm cờ phân biệt FT độc lập do BE tính, mặc định mọi gói cũ có NORMAL. Chỉ CLOSED loại FT độc lập mới cho TaskId NULL, ClosedAt/ClosedBy phải có, không cho DISPATCHED. Kiểm cả trạng thái revision khi xác nhận, khóa quan hệ lịch sử, truy vấn thống kê, trigger và kết quả JOIN bỏ sót gói không task.
- Đề xuất bảng liên kết có FK phiên bản và kết quả, chỉ mục duy nhất với kết quả còn chiếm chỗ. Giải phóng bản trả/rút trong cùng giao dịch, giữ lịch sử bản cũ và tính duy nhất với bản đã xác nhận. Khi nâng cấp phát hiện JSON lịch sử trùng hoặc sai liên kết thì xuất danh sách để đối soát. Không xóa, chọn ngẫu nhiên hoặc phát công khai hàng loạt.
- Không tạo gói NORMAL giả và không tạo một bộ API sửa chữa song song. Tránh thay đổi thuật toán hoàn tất nghĩa vụ NORMAL, truy vết LD06 và khóa tuyến cho gói hiện hữu. W43 và sửa bản trình phải kiểm lại trạng thái, hủy phần giữ chỗ thích hợp, không âm thầm đổi danh sách đã xác nhận.

### B. Công khai và ảnh

- W10 có reports[].points[].defectIds, ETag phủ cả nguồn. W46 có danh sách Report và tổng lỗi của Case, ETag theo Case. Hai lần W46 bằng nhau không chứng minh nguồn hay nghiệm thu còn nguyên. W45 trong `CaseWorkflowRepository.cs` đang kiểm lại phạm vi và tiến độ nhưng có thể cho FT hoàn tất sau W23. `ReporterRepairProgress.cs` có thể ra NOT_STARTED khi chưa W31. Không dùng các giá trị này làm bốn nhãn mới.
- Đề xuất một bộ tính phạm vi dùng chung trên BE. Khi xác nhận, khóa bản đợt hiện tại, kiểm phiên bản, lấy kết quả và liên kết điểm còn hiệu lực, chốt ảnh AFTER và ghi quyền cho từng chủ Report cùng giao dịch. Mỗi Report có khóa chống lặp theo lần xác nhận, phân biệt lỗi và lần sửa. Chỉ ghi sự kiện thông báo sau khi có kết quả bền vững, dùng outbox hiện có. Lỗi lưu bắt buộc thì rollback. Không có phản ánh thì đóng bình thường.
- Liên kết chưa xác minh, gộp/tách trùng lúc, thiếu tập bằng chứng công khai hoặc Report được xác minh sau xác nhận cần đối soát nội bộ và tính lại có kiểm quyền. Tránh khóa vô thời hạn một nghiệm thu hợp lệ vì thiếu người nhận. Khi liên kết bị thu hồi phải ngừng cấp ảnh và ghi lý do. Chỉ chạy lại cho đúng bản được xác nhận và đúng chủ, không tạo thông báo trùng.
- `ReporterLifecycleRepository.cs`, `ReporterLifecycleRepository.SupplementRequests.cs` và M13 hiện đọc lịch sử công bố. Đề xuất danh sách, M12, M13 dùng cùng nguồn trạng thái, mốc xác nhận, lý do đã lọc và tham chiếu ảnh theo Report. Khi có yêu cầu ảnh, xác thực lại chủ và quyền với đúng bộ, kể cả khi hai Report cùng A. Trả bản hiển thị đã loại EXIF/GPS và dấu nhận diện nội bộ, tránh lưu đệm chung. Không cấp URL kho gốc. W35 và evidenceIds W45 không thay thế đường đọc này.
- Giữ W45 cho tương thích với khách cũ, kiểm điều kiện mới cả khi replay và lúc đọc lịch sử. Cấm công khai hoàn tất trước mốc hoặc gửi trùng sau W31. Nếu cần hiển thị theo dõi của PM, đề xuất một lần đọc nhất quán cho từng Report, bao gồm phiên bản nguồn và tiến độ. Không cần PM bấm thêm.

### C. Tuyến, điểm và nguồn

W37 cung cấp tuyến hoặc danh sách ứng viên. PM chọn rõ tuyến trên UI, xem W39, gửi routeId và verificationTargets qua W19 hoặc W32, chờ W10 rồi W14/W15. Chưa có lệnh lưu tuyến riêng trên W37. W39 trả sectionId và geometryVersion, chưa trả roadSectionVersionId mặc dù resolver có. Đề xuất danh sách tuyến theo dự án và ánh xạ từng đoạn có phiên bản trong cùng snapshot, tái kiểm trên đường ghi. Rà cách tạo và công bố CrewTaskRoutes, CrewTaskRouteSections, DroneRouteStrips từ dự án mới. Chưa thấy đường ghi đủ trong dịch vụ chính. Không dùng fixture làm quy trình thật. Giữ giới hạn 60 m và hai đầu tuyến khi điều phối, không gán theo lựa chọn đầu tiên.

### D. Nguồn khung AI

W12 dùng missionId. `CandidateDecisionRepository.Ai.cs` trả 409 source_not_ready nếu thiếu dbo.AiMissionFrames. Chưa thấy tác vụ ghi bảng từ B6 trong mã chính. Đề xuất ghi liên kết bất biến giữa job, mission, leg, clip và phiên bản, frame, thời điểm, vùng khoanh nếu có cùng hệ tọa độ, phiên bản hình học và sourceId. W13 kiểm lại cùng phiên bản, chặn nguồn đã thay. W33 hoặc ảnh mới nhất không đủ chứng minh liên kết. Dữ liệu vắng thì hiển thị lý do, không cho duyệt nhầm.

### E. Tổng quan và nhân sự

GET projects/overviews?ids= trả dữ liệu từng dự án. Đề xuất chỉ bổ sung tổng theo quyền khi đã thống nhất công thức, thời điểm chốt, mẫu số tiến độ và thứ tự ưu tiên. Phân biệt thiếu dữ liệu với số 0. GET members, member-contacts, members/eligible có phản hồi ở QA. W17 cần routeId và cursor, so crewId với member.userId. Không lấy membershipId, assignmentId hay tên. W40 chỉ chọn người đủ điều kiện. Có thể thêm bộ lọc người trước phân trang nếu cần. Chưa xác thực tài khoản PM trên máy chủ.

### F. Khởi động và chất lượng bàn giao

`HandoffBootstrap.InitializeAsync` chạy seeder mỗi lần khởi động. `SandboxSeedGuard.ReadSchemaAsync` kiểm chính xác danh mục bảng, bộ cài R4 thêm bảng sau khi seed nên tái khởi động lỗi SchemaMismatch. Cần kiểm riêng DB mới, DB đã cài đúng phiên bản và DB lạ. Giữ xác minh owner, sandbox và registry. Không nới toàn bộ danh mục, không xóa dữ liệu. Khôi phục /ready với kiểm DB, kho riêng, mail. Tách các lỗi hợp đồng, kiến trúc và môi trường font khỏi kết quả kiểm thử nghiệp vụ.

## Điều kiện nghiệm thu và triển khai

Không còn câu hỏi chặn thiết kế đợt chỉ FT. Phạm vi API mới, tên trường, chính sách xử lý dữ liệu lịch sử, tài nguyên ảnh và SQL đều cần đối chiếu khi Implement. Các đề xuất C–F chưa là hợp đồng mới. Xem kế hoạch để chạy TDD từng phần. Ở thời điểm lập kế hoạch, code, schema và OpenAPI vẫn giữ theo bản nền.


## Hợp đồng và cách lưu đã triển khai

- W25 nhận ít nhất một dòng NORMAL hoặc một kết quả Fast Track. W24/W26 phân loại `NORMAL` và `FAST_TRACK_ONLY`. W26 cấp `canConfirm` cho Supervisor ở nhánh chỉ Fast Track. W31 nhận `planRevisionId`; cần `round` nếu có NORMAL. Chỉ nhánh có NORMAL giải phóng khóa tuyến.
- [Nâng cấp SQL](RC4-WEB-PM-06.schema.sql) áp dụng sau B5. `FastTrackOnly` có giá trị mặc định 0. Ràng buộc SQL cho phép gói chỉ Fast Track đã đóng có TaskId NULL và yêu cầu thông tin đóng đầy đủ. Dùng danh sách kết quả của bản hiện hành và kiểm tra trong giao dịch Serializable khi trình và xác nhận. Kiểm trùng theo mã kết quả và lỗi đã xác định. Bản trả hoặc rút giải phóng phần Fast Track. Giữ nguyên mô hình JSON của B5 và không có unique index SQL cho thành viên Fast Track.
- W31 tự ghi kết quả công bố và outbox theo từng Report đủ căn cứ trong cùng giao dịch. Tải lại chứng cứ trước khi cấp ảnh. W45 còn phục vụ cơ chế cũ trong phạm vi được phép. Báo cáo nhận `publicStatus` và `afterPhotoIds`. Tải ảnh có xác thực chủ Report, mã theo từng Report và JPEG tái mã hóa. Với vòng chỉ xác minh lại, nguồn hoàn công là vòng sửa đã đạt. Ảnh gốc vẫn thuộc hồ sơ kiểm toán.
- `ListProjectRoutes` cung cấp bộ chọn tuyến cho PM và Supervisor, W39 thêm `sections[].roadSectionVersionId`. W17 nhận `crewId=member.userId` trước phân trang. `projects/overviews` tiếp tục trả theo từng dự án.
- W12 vẫn trả `source_not_ready` khi thiếu nguồn khung của chuyến. Đầu ghi B6 → `AiMissionFrames`, đường cấu hình tuyến/dải cho dự án mới và định nghĩa tổng liên dự án chưa có bằng chứng đủ để triển khai trong gói này.
- Kiểm thử API chạy với SQL cô lập. Quy trình áp schema và khởi động lại đã có ca kiểm thử. Bản BE đang phục vụ QA dùng chung và server chưa được nghiệm thu theo đợt 06.

Gói dùng chung cho FE ở `D:/RoadGuard-Bo-Test/ROADGUARD-WEB-MOBILE-DOT-06-IMPLEMENT`. Thư mục WEB và MOBILE có OpenAPI, UI flow và mục lục API riêng. File kịch bản kiểm thử và gợi ý dựng HTML nằm ở gốc.
