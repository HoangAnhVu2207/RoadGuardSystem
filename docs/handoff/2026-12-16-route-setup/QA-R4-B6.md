# Nghiệm thu Web và Mobile · R4 và B6

Ca dưới đây là tiêu chí cần chạy. Khi điền kết quả, ghi môi trường, build/commit, ID tuyến và nhiệm vụ, HTTP status, ảnh màn hình của từng client và dữ liệu xử lý video đã quan sát.

## Hai mép đường

Dùng hai LineString hoặc Polyline mở, một trái và một phải. Giữ hai đầu mở và mặt đường rỗng. Dịch vuông góc từ tim theo mét, mỗi bên bằng `widthM/2`, rồi chuyển về `[kinh độ, vĩ độ]`. Trái/phải theo chiều tăng lý trình, kể cả lúc Drone bay ngược. Làm mượt quanh nơi đổi rộng chỉ trong lớp hiển thị. Giữ nguyên lý trình API và ID đã chọn khi trao đổi với BE.

## Ca 9 km · Một vị trí giữa ở mỗi chặng

| Lý trình | Bề rộng toàn phần | Mỗi mép cách tim |
|---|---:|---:|
| 0–2.600 m | 3 m | 1,5 m |
| 2.600–3.400 m | 4 m | 2 m |
| 3.400–9.000 m | 5 m | 2,5 m |

Web dùng W39 và W40 để giao một nhiệm vụ cho một Operator. Gửi W32 với ba dòng CENTER 0–3.000, 3.000–6.000, 6.000–9.000 m. Khoảng đầu vượt qua mốc đổi rộng 2.600 m, khoảng giữa vượt qua mốc 3.400 m. M16 thấy ba thẻ, mỗi thẻ một ô. Chọn chặng giữa để làm nổi đúng 3.000–6.000 m trên cả hai mép. Hai nét phải xuyên suốt, đổi rộng mượt, giữ khoảng cách đúng ở phần ổn định và không đứt tại ranh giới chặng.

Chạy thêm ca lịch sử khi W39 trả một dải liên tục và dải bổ sung theo đoạn. Web gửi một dòng cho từng dải và khoảng thật, chia tiếp nếu vượt 3.000 m. Số dải lấy từ W39, không suy từ bề rộng. Kiểm W32 chế độ mới với cùng tuyến hợp lệ khi W39 không có dải cấu hình.

## Ca 4 km · Hai chặng, ba vị trí nộp

| Mã | Thao tác | Kỳ vọng |
|---|---|---|
| R4-ROUTE-01 | Dùng dự án cần chọn đường thủ công. PM đọc `ListRouteCandidates`, xác nhận thứ tự/chiều, tạo tuyến mới rồi mở W39 từ Location. | 201, có ETag và W39 đọc đúng cùng `routeId` / `geometryVersion`. Tuyến mới xuất hiện trong `ListProjectRoutes`. |
| R4-ROUTE-AUTO | Dự án chưa có tuyến, toàn bộ nguồn đủ và chỉ tạo được một đường liên tục. Công bố tập phân đoạn hoàn tất nguồn rồi đọc `ListProjectRoutes`. | BE tạo một tuyến khi công bố. Mở W39 bằng mã thật. Tải lại giữ cùng mã. |
| R4-ROUTE-02 | PUT với ETag W39 rồi gửi thay đổi khác bằng ETag cũ. Gửi lại đúng payload với cùng khóa đã dùng. | 200 giữ `routeId`, lần ghi mới với ETag cũ trả 412. Retry cùng nội dung trả kết quả lệnh cũ. |
| R4-ROUTE-03 | Thử tập chưa công bố, hai đoạn đứt, nguồn vừa thay đổi hoặc người dùng ngoài phạm vi. | Hiện cảnh báo riêng, giữ nháp. Phân biệt lỗi nguồn và lỗi quyền với danh sách rỗng. |
| B6-POS-01 | W32 gửi đúng [mẫu](W32-4KM.json). Đọc W38, W33, M15 và M16. | Trả `MISSION_POSITIONS`. Hai nhóm lịch trình, ba `legId`. Chặng đầu chỉ hai ô trái/phải, chặng sau một ô giữa. |
| B6-POS-02 | Thử trùng vị trí cùng khoảng, khoảng rỗng, chồng một phần, thiếu đầu/cuối hoặc chặng dài 3.001 m. | W32 trả 422 `invalid_scope` cho từng kế hoạch sai. |
| B6-POS-03 | M32 → M17, M25–M29 rồi M18 gửi clip trái và clip giữa. Tải lại M16/M19. | Vẫn thấy thiếu ô phải dù đã gửi hai video. Gửi cùng nội dung video cho ô khác bị từ chối. |
| B6-POS-04 | PM xem W33, xác nhận vị trí qua `confirmDroneStrips` sau khi rà hình ảnh. Yêu cầu bổ sung hoặc thay clip phải trong ca riêng. | GPS/độ phủ dọc hiển thị riêng với xác nhận hình ảnh. Clip phải được thay/bổ sung đúng ID, clip trái và giữa giữ nguyên. |
| B6-POS-05 | Tạo hai nhiệm vụ cùng tuyến với lựa chọn khác nhau và đọc thêm một nhiệm vụ cũ. | Giữ nguyên phiên bản tuyến và snapshot từng chuyến. Nhiệm vụ cũ tiếp tục dùng dải và chặng hiện có. |
