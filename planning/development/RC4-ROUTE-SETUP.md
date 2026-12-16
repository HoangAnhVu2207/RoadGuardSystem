# RC4 · Từ phân đoạn đã công bố đến tuyến giao việc và dải bay

**TARGET_CONFIRMED** với luồng thiết lập tuyến và chọn vị trí quay theo chặng | Nền `anh` `98547def`, cha `9cfadaa0` | 16/12/2026. Mục cuối ghi thực thi và kiểm chứng. Tài liệu tích hợp Web/Mobile dùng [bản bàn giao R4/B6](../../docs/handoff/2026-12-16-route-setup/README.md).

## Constitution

Một mã tuyến nghiệp vụ ổn định trong dự án. BE quyết định phiên bản từ nguồn đã công bố, quyền và bảo hành. Web PM xác nhận đường đi, Mobile tiêu thụ snapshot của nhiệm vụ. Giữ lịch sử và dữ liệu dự án cũ. Không tạo thiết bị, seed, ghi trực tiếp SQL qua FE hoặc suy mã tuyến từ ID khác. Tách phát hành tính năng này khỏi deploy bản 98547def.

## Specify

CURRENT_VERIFIED ở mã nền

- GeometryWorkflowPersistenceService.cs công bố bộ phân đoạn theo roadSectionVersionId. Work-package cung cấp đoạn và bảo hành. Chưa có luồng ghi mapping R4 từ bước này.
- CrewTaskRoutesController.cs và CrewTaskRouteResolver.cs đọc GET /api/v1/projects/{projectId}/routes (ListProjectRoutes, PM/Supervisor, items và nextCursor), W39 chi tiết, W40 PM chọn người. Danh sách có thể rỗng do chưa có mapping, schema thiếu hoặc mapping hỏng. Kiểm tra schema độc lập trước khi kết luận.
- DroneMissionRepository.Geometry.cs kiểm từng đoạn và đúng một bộ PUBLISHED. DroneMissionRepository.cs cần dải, điểm lý trình, EngineeringUtmSrid và bốn tham số chiếu. W39 có dải chưa chứng minh W32 tạo được chuyến.
- RoutingMapRepository.Verification.cs và FieldInspectionWorkflowRepository.NormalFollowUp.cs tra mapping hiện hành. Thay liên kết có thể ảnh hưởng Case và NORMAL chưa kết thúc.

## Clarify và thiết kế đề xuất

Đề xuất R4 cho dự án cũ và mới, tự tạo ánh xạ khi đã đủ toàn bộ đoạn và đường đi duy nhất. Chỉ yêu cầu PM xác nhận khi còn nhiều khả năng. Chặn tuyến đứt hoặc chưa đủ đoạn. Việc chọn vị trí quay chỉ thuộc nhiệm vụ bay.

```mermaid
flowchart LR
 P[Đoạn đã công bố] --> S[Xác định đường đi, PM chọn nếu mơ hồ]
 S --> R[BE lưu routeId và geometryVersion]
 R --> L[ListProjectRoutes và W39]
 L --> C[W40 và giao Crew]
 L --> V[W37 đối chiếu điểm Reporter]
 L --> F[PM chọn vị trí quay từng chặng và xem trước]
 F --> D[W32 giao chuyến]
 D --> O[M15 M16 và nộp MP4 theo từng vị trí]
```

### Hợp đồng Web khi có R4 Route Setup

Dùng tiền tố /api/v1/projects/{projectId}. PM đúng dự án mới được ghi. Đọc và ghi theo quy tắc xác thực Web hiện hành. Không trao quyền thiết lập cho Crew hay Operator.

| operationId | Lệnh | Dữ liệu và kết quả |
|---|---|---|
| ListRouteCandidates | GET /route-candidates | Danh sách phân trang, từng đoạn có roadSectionId, roadSectionVersionId, segmentSetId, đầu cuối WGS84, chiều dài, nguồn rộng, bảo hành, cảnh báo, tuyến đang dùng. Phân biệt thiếu schema với danh sách rỗng. |
| CreateProjectRoute | POST /routes | sections[] theo thứ tự, mỗi dòng gồm ba ID trên và reverseSection. Trả 201 với routeId, geometryVersion, ETag và Location tới W39. |
| ReplaceProjectRoute | PUT /routes/{routeId} | Cùng cấu trúc, If-Match. 200 giữ routeId, trả phiên bản hiện hành và ETag. W39 cần trả ETag tương ứng. |
| W32 | POST /drone-missions | Một lần giao, mỗi vị trí quay là một dòng legs. Xem đề xuất bên dưới. |

Ghi kèm Idempotency-Key theo chuẩn repo. Cùng khóa và payload trả lại kết quả cũ, đổi payload trả 409. Chống hai lần tạo trùng khác khóa bằng khóa dự án và nhận diện cùng chuỗi đoạn kể cả đảo toàn tuyến. Không tự gộp các nhánh dùng chung đoạn. Phải kiểm khóa xung đột Crew theo các đoạn giao nhau khi cho phép dùng chung, tránh tạo bản sao để lách khóa tuyến. Nếu chưa bảo đảm được, trả 409 khi chồng đoạn đang giao.

400 sai định dạng, 401 thiếu phiên, 403 thiếu quyền, 404 ngoài phạm vi đọc, 409 nguồn đã đổi hoặc đang sử dụng, 412 ETag cũ, 422 đường đứt hoặc cấu hình sai, 503 thiếu schema. Dùng envelope hiện hành, trả mã lỗi và ordinal vi phạm cho Web. Giữ invalid_scope và route_projection_unavailable của W32. FE giữ nháp khi tải lại, không tự ghi đè.

### Dữ liệu và kiểm soát phiên bản

1. Khóa đọc lại dự án, tập công bố, liên kết và công việc trước khi ghi. Đúng dự án, đúng phiên bản, mỗi đoạn một lần, một bộ PUBLISHED mỗi phiên bản, offset hữu hạn liên tục từ 0 đến chiều dài sau làm tròn 3 chữ số. Dùng quan hệ đầu cuối đã xác thực, không dùng ngưỡng GPS 60 m để nối đoạn. Không suy chiều từ điểm gần nhất. Đảo tọa độ và offset cùng nhau, bỏ đúng đỉnh trùng. Chặn khoảng trống, nhánh chưa chọn, hình học mơ hồ.
2. BE tính centerline [lng,lat], ordinal từ 0, fromM/toM tích lũy, rộng toàn phần, bảo hành theo nguồn dự án. Không kéo dài hạn của đoạn khác. Kiểm quy tắc hạn từng đoạn tại đường giao. Không chặn hoàn thành việc đã giao trong hạn. Không dùng trung bình khi profile đổi rộng trong một đoạn. B2 UNIQUE theo RoadSectionId nên cần lớp khoảng rộng riêng nếu một đoạn chứa nhiều mức rộng, giữ một dòng mapping và tương thích W39/M16. Nếu chưa hỗ trợ phải báo cụ thể trước khi lưu.
3. Lưu nguồn segmentSetId, chiều và phiên bản bất biến cùng mapping hiện hành trong một giao dịch. Không xóa hàng cha có FK. Token ASCII tối đa 128 ký tự vì B2 cho 200 nhưng B6 chỉ 128. Giữ bản cũ nếu nội dung y hệt. Dữ liệu cũ thiếu chiều phải xác minh lại khi thay, không mặc định xuôi. Không tự đổi tuyến khi publish. Đánh dấu nguồn cũ cho Web, khóa giao mới khi nguồn đã thay. Chặn thay mapping đang có Case phụ thuộc, gói mở, nhiệm vụ chờ nhận/đồng bộ, NORMAL chờ W31 hay mission đang chạy. Kiểm cả đường publish và đường giao để tránh tranh chấp. Cho phép kết thúc snapshot cũ.
4. W32 mới lấy yêu cầu quay từ nhiệm vụ. Kiểm khoảng liên tục sau khi nhóm các dòng trùng khoảng, mỗi chặng dài tối đa 3.000 m, mỗi nhóm có ít nhất một vị trí duy nhất theo mã, không chồng một phần. Tạo các ô kiểm độ phủ bằng cách cắt theo đoạn và phân đoạn đã công bố. Lưu snapshot theo mission. Không ghi lựa chọn PM lên tuyến, không tăng geometryVersion khi đổi vị trí quay.
5. Bản hiện tại đọc dải và dữ liệu phép chiếu từ DB. Chỉ xóa giao diện cấu hình vẫn khiến dự án mới kẹt W32. Phải kiểm đường xử lý MP4 từ dự án trống đến M19 mà không seed cấu hình riêng. Tách nguồn dữ liệu định vị hiện hữu khỏi lựa chọn vị trí quay. Không bỏ kiểm tra GPS, không tự đặt ngưỡng. Nếu thiếu căn cứ để đánh giá thì báo rõ, không tự xác nhận đúng làn. Cách xử lý tuyến thiếu dữ liệu phép chiếu cần được kiểm chứng trước khi phát hành.

## B6 · Một chặng có thể yêu cầu nhiều video

**TARGET_CONFIRMED** Luồng giao bay đã chốt. Web gửi `planMode: "MISSION_POSITIONS"` khi môi trường đã có bản hỗ trợ. Các chuyến đã lưu và Web đời trước tiếp tục dùng chế độ dải tuyến khi vắng `planMode`.

### Web PM

1. Chọn tuyến, xem chiều dài, số đoạn, tình trạng hình học và mũi tên chiều tăng lý trình.
2. Xác nhận phạm vi quay. Chia chặng tối đa 3.000 m. Đề xuất mặc định Giữa đường, PM thay riêng từng chặng bằng cách chọn vị trí quay. Có thể chọn nhiều vị trí như Làn trái và Làn phải. Phân biệt Mép trái, Làn trái, Giữa đường, Làn phải, Mép phải. Mỗi vị trí được chọn đúng một lần. Không tự thêm clip giữa khi PM chỉ chọn hai bên. Không tự chọn theo bề rộng.
3. Xem trước số chặng và tổng số video, tô sáng từng khoảng trên bản đồ. Trái/phải theo chiều lý trình tăng, kể cả khi Operator bay ngược. Thay lựa chọn chỉ cập nhật nháp của nhiệm vụ này.
4. Chọn một Operator qua W40 và giao một lần qua W32. Không thêm màn hình, API hay bước lưu cấu hình Drone. PM không nhập thông số GPS.

| Chặng | Lý trình | Vị trí PM yêu cầu | Số video |
|---|---|---|---:|
| 1 | 0–3.000 m | Làn trái, Làn phải | 2 |
| 2 | 3.000–4.000 m | Giữa đường | 1 |
| Tổng | 4.000 m | Một nhiệm vụ, một Operator | 3 |

### Mobile Operator

M15 → M16 hiển thị hai thẻ chặng. Chặng 1 có hai ô nộp độc lập. Chặng 2 có một ô. Sau M32 và M17, chọn MP4 có GPS nhúng cho từng ô, upload M25–M29, chờ VERIFIED, gửi M18 đúng legId. Dùng M19 theo dõi xử lý và độ phủ. Phân biệt số clip đã gửi và kết quả kiểm tra. Không lấy số video làm số chặng.

### Ánh xạ cho BE và FE

Giữ một legId riêng cho từng ô nộp. Ví dụ W32 có ba dòng legs với ba UUID khác nhau. Hai dòng đầu cùng khoảng 0–3000, stripId lần lượt LEFT_LANE và RIGHT_LANE. Dòng cuối 3000–4000 có stripId CENTER. Hai mã khác là LEFT_EDGE và RIGHT_EDGE. Đối với chế độ lịch sử, dùng stripId thật do W39 trả.

Với nhiệm vụ mới, nhóm theo cặp fromM, toM trong cùng mission, sắp theo lý trình, sắp ô từ trái sang phải. Giữ legId qua retry và thay clip. Giữ nguyên cách đọc nhiệm vụ cũ và quan hệ parentLegId của yêu cầu bổ sung. Nghiệm thu cần kiểm lần lượt các trường hợp sau.

- Chỉ có trái và giữa thì còn thiếu phải tại chặng 1. Không báo đủ vì đã nhận hai clip cho hai chặng.
- Thay clip phải không đổi clip trái và giữa. Chặn dùng lại một video cho hai ô. Tải lại màn hình vẫn đúng vị trí.
- Hai nhiệm vụ cùng tuyến được chọn vị trí khác nhau mà không thay đổi lịch sử. Tuyến 9 km với ba vị trí giữa ở ba chặng vẫn chỉ cần ba video.
- GPS dọc tuyến không tự chứng minh quay đúng làn. Giữ bước rà hình ảnh khi chưa đủ bằng chứng về bề rộng. Không suy đạt từ tên tệp hoặc nhãn PM chọn.

## Kiểm chứng trước phát hành

- Hai lượt tự rà tập trung vào quyền PM và phạm vi dự án, khóa và replay, nguồn hình học hiện hành, khả năng đọc snapshot/dải lịch sử, đồng bộ hợp đồng và nâng cấp dữ liệu. Sửa tham số SQL xác nhận độ phủ thành decimal có scale 3 sau khi ca MP4 thật phát hiện bị làm tròn xuống phần lẻ.
- Kiểm Docker với 3 MP4 gốc có GPS nhúng trên tuyến R4 và trên ánh xạ hình học cũ. Cả hai ca đã nhận upload, xử lý GPS và xác nhận bề rộng trong các khoảng đủ GPS. M19 vẫn trả `complete=false` vì các khoảng hở GPS. Ca tuyến 9 km xác nhận kế hoạch và snapshot qua W39/W32/M15/M16, với ba chặng CENTER và bề rộng 3/4/5 m.
- Kiểm SQL cô lập: 9 ca tuyến/công bố và 44 ca hồi quy công bố/giao Crew/điều phối Reporter/NORMAL đều đạt. Lượt kiểm phát hành đạt 88/88 ca HTTP, gồm hợp đồng Swagger, khởi động server, B6 và upload. Toàn bộ unit đạt 1.677/1.677 với font DejaVu Sans như CI. Các lượt có thể giao nhau, giữ số đếm theo từng lượt.
- Áp dụng SQL trên bản sao cục bộ có dữ liệu. Thử lỗi cuối batch để xác minh rollback, chạy cùng batch hai lần, kiểm đếm dự án, người dùng, tuyến và chuyến bay. Luồng nâng cấp dùng schema trong commit đã ghim và SQL backup của quy trình phát hành. Đợt này dùng nâng cấp cộng thêm.
- E2E giao diện, bay đủ video toàn tuyến 9 km và thao tác tạo dữ liệu trên máy chủ dùng chung nằm ngoài các ca cục bộ trên.
- Phép dựng tuyến hỗ trợ UTM 32648/32649 cùng hệ tọa độ và yêu cầu đầu cuối trùng theo hình học nguồn. Trường hợp không ghép được vẫn có thể công bố phân đoạn, và PM đọc cảnh báo qua danh sách ứng viên trước khi lập tuyến. Các ca đua trực tiếp PUT với W19, W31 và W32 chưa được chạy riêng.
