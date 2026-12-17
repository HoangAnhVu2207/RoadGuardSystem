# Web PM và Giám sát · B08 và B09

Ngày hiệu lực phân công dự án theo giờ Việt Nam (UTC+07:00), gồm cả validFrom và validTo nếu có. Ngày bàn giao và ngày bảo hành giữ nguyên YYYY-MM-DD. Thời điểm giao, nhận, ký ảnh, đồng bộ và hạn có giờ vẫn là thời điểm tuyệt đối. Không cộng thêm 7 giờ vào dữ liệu gửi BE.

Thử phân công chỉ hiệu lực ngày 17/12/2026. Tại 16/12 16:59:59Z chưa hiệu lực, từ 17:00:00Z có hiệu lực, tới 17/12 17:00:00Z hết hiệu lực. Quyền còn phụ thuộc vai trò, trạng thái và dự án.

Dùng asOf của GET /api/v1/projects để giải thích thời gian. Khi đổi ngày tải lại trang đầu, cả mặc định và sort=name, đối chiếu primaryProjectManagerUserId và GET /api/v1/projects/{projectId}/members. PM ngoài phạm vi vẫn bị chặn. Không lùi ngày bàn giao, không tạo lại QA12-01, không coi mọi 403 là chưa tới ngày.

## W18 · Đối chiếu điểm trước khi giao

Sau W19 lưu taskId và lựa chọn của PM. W18 GET /api/v1/projects/{projectId}/crew-tasks/{taskId} trả thêm verificationTargets ở cấp gốc khi PM đọc FIELD. Ghép PmFieldReadAdditions trong openapi.b09.json vào W18Response riêng nhánh này. Không yêu cầu trường mới ở vai trò hoặc loại việc khác.

Phản ánh dùng đủ caseId, reportId, pointId. Hậu kiểm dùng sourceResultId, pointId kể cả khi có phản ánh cha. Đối chiếu tập khóa từng loại sau khi chuẩn hóa UUID. Bỏ qua thứ tự. Nếu thiếu trường, sai nguồn, trùng pointId hoặc thiếu/thừa điểm, giữ nháp, hiện điểm sai và dừng trước W20. Khi mở nháp từ máy khác, hiển thị điểm đã lưu để PM kiểm lại.

W18.cases.json chứa các mảng ID giả lập dùng làm verificationTargets. Thử hai nháp cùng tuyến, cùng hạn và hai điểm mỗi nháp, khác Report thứ hai. expected đảo thứ tự vẫn đạt, differentReport phải bị phát hiện, followUp chỉ có hai khóa. Chỉ giao khi đúng dự án, tuyến, DRAFT, FIELD, ASSIGN, hạn, chính sách và Crew. W20 POST .../{taskId}/assign giữ If-Match nguyên ETag W18 và khóa idempotency của lệnh. Khi xung đột đọc lại W18 trước khi thử lại. W19, W20 và bundle Crew giữ hợp đồng cũ.
