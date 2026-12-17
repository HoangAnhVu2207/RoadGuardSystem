# PM29 · Web PM và Giám sát

TARGET_CONFIRMED · 17/12/2026. Nguồn BE-UX-PM-SUP.md nhiệm vụ 29, nhánh anh từ 1da39eb9. Hai thay đổi L01 có sẵn ở DroneMissionRepository.Portfolio.cs và OperationsHttpTests.cs. Giữ nguyên tài liệu nháp ngoài phạm vi.

[Ma trận L01, C01–C10, M01–M02 và kiểm thử](../../docs/handoff/pm29/README.md). Chỉ thêm trường và tham số tùy chọn, kiểm tra quyền trước khi lấy trang. Không đổi schema, không reset QA. Kiểm tra chéo ảnh và quyền, hợp đồng, bộ lọc, ngày Việt Nam và cursor. Các chỉ số chưa có quyết định giữ ngoài phạm vi.

CI nhanh chỉ áp dụng cho push đơn trên anh/deploy khi toàn bộ đường dẫn thuộc danh sách an toàn trong tests/CI/ci_scope.py. Vẫn build, format, chạy unit, hợp đồng và HTTP với SQL. Các trường hợp khác gồm develop, lịch đêm, thay đổi chưa phân loại và PM29 chạy đầy đủ. Chỉ chuyển server sau khi xanh, xác minh SHA, khóa, dung lượng và thông báo News. Chuẩn bị image trước gián đoạn, tái sử dụng AI/MinIO khi đầu vào không đổi và image khớp container hiện hành. Luôn sao lưu, giữ đường rollback, kiểm tra health và API sau chuyển.
