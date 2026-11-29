# Report Possible Matches

- `TARGET_CONFIRMED` Owner chọn phương án A trong Task B, duyệt bắt đầu ngày 29/11/2026. Bán kính khởi điểm 100 m. Quyết định REPORT `LINK_EXISTING` mới vào khiếm khuyết đã được xác nhận sửa xong trả 409 `repaired_defect_requires_recurrence_review`.
- Base `origin/develop` là `b6d5694fec9c3e79da6a5cd69650487a1f761800`. Worktree `codex/anh-review-report-possible-matches` bắt đầu sạch. Checkout trước đó `dd64412bc9e1ce629d86c316e3300aa72e12e981` có hai script local AI sửa dở và các tệp thử cục bộ chưa theo dõi.
- Phạm vi gồm API GET PM theo dự án, ảnh gốc và ảnh bổ sung đã xác minh, khoảng cách WGS84, phân trang, quy tắc REPORT khi ghi Candidate, kiểm thử HTTP/SQL và bàn giao. Codex là writer của diff thuộc worktree này, gồm các đăng ký DI và manifest test.
- API dùng ảnh được chọn trong liên kết Report–Case hiện hành. Tìm ảnh gần nhất của từng Report cùng dự án. Vị trí dùng metadata chụp lưu sẵn. Bán kính chỉ dùng tìm ứng viên. Quyết định gom Case và ghi nhận khiếm khuyết do PM thực hiện.
- Lệnh Candidate giữ thứ tự xác thực và kiểm tra phiên bản hiện tại trước khi kiểm tra xác nhận sửa chữa theo `ReporterRepairProgress`. Giữ lịch sử Report, Case, Candidate và kết quả xử lý.
- [Contract và hướng dẫn tích hợp cho FE](../../deploy/fe-handoff/REPORT-POSSIBLE-MATCHES.md).
