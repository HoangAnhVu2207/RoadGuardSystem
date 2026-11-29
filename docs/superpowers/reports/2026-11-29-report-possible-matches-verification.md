# Kiểm thử Task B · Đối chiếu phản ánh

**Base `origin/develop`** `b6d5694fec9c3e79da6a5cd69650487a1f761800`

**Commit triển khai đã kiểm thử** `6a7c1c4e60b50aa5e22aa6418dec28565e194f16`

**Nhánh local** `codex/anh-review-report-possible-matches`

Checkout ban đầu ở `dd64412bc9e1ce629d86c316e3300aa72e12e981` trên `codex/huy-review-warranty-schedule`. Hai tệp tracked đang sửa là `tests/local-ai/run-studio-playwright.ps1` và `tests/local-ai/start-studio.ps1`. Các tệp thử và tài liệu chưa theo dõi vẫn ở checkout đó. Task B dùng worktree riêng bắt đầu sạch.

## Kiểm tra theo từng task

| Task | Kết quả | Bằng chứng |
| --- | --- | --- |
| B0 · Base | PASS | Lấy `origin/develop` mới trước khi tạo worktree. Build ban đầu và 4 ca API baseline qua. |
| B1 · Contract | PASS | Swagger kiểm endpoint, query, trang kết quả và mã lỗi khi ghi Candidate. Các metadata tìm kiếm nằm trong DTO trang. |
| B2 · Truy vấn khoảng cách | PASS | HTTP dùng SQL Server thật. Ảnh ứng viên gần khoảng 11 m và 88 m xuất hiện, ảnh khoảng 110 m bị loại. Lấy ảnh bổ sung gần nhất của mỗi phản ánh, bỏ ảnh dự án khác hoặc GPS thiếu hay sai phạm vi. |
| B3 · Quyền và đầu vào | PASS | Kiểm PM trong dự án, PM dự án khác, Supervisor, Reporter và Crew. Giới hạn 1–50, bán kính phía BE và cursor gắn theo phạm vi. |
| B4 · API | PASS | Kiểm cookie Web, Bearer, `no-store`, 400, 401, 403, 404, 409 và `GPS_MISSING`. Kiểm phân trang và làm mới cursor khi gom Case. |
| B5 · Defect đã sửa | PASS | Luồng sửa Normal qua HTTP. PM liên kết được trước khi Supervisor xác nhận. Sau xác nhận, phiên bản cũ trả 412, yêu cầu mới trả `409 repaired_defect_requires_recurrence_review` và yêu cầu đã thành công trả lại biên nhận cũ. SQL xác nhận yêu cầu bị từ chối không ghi quyết định hay liên kết. |
| B6 · Gom Case | PASS | Kiểm ETag Case đích và phiên bản Case nguồn cũ trả 412. Gom hợp lệ giữ lịch sử, Case nguồn hết phản ánh chuyển `Linked`, Case đích giữ `Open`. SQL xác nhận không tạo Defect, nhiệm vụ, thông báo hoặc công bố cho các hồ sơ thử. |
| B7 · Bàn giao | PASS | Hướng dẫn Web/Mobile, index FE, Knowledge Space dự án và changelog BE đã cập nhật. |
| B8 · Kiểm tra cuối | PASS | Build, format, hồi quy tập trung, manifest CI cục bộ và hai lượt tự review. |

Ca mới đặt trong `CaseReportDetailsHttpTests` và dùng SQL Server thật để kiểm contract, kiểm quyền và kiểm dữ liệu trong cùng một luồng. Ca guard nối vào `CloseoutNormalJourneyHttpTests` để dùng đúng bước Supervisor xác nhận sửa chữa. Việc thêm tính năng dùng schema hiện có.

## Kết quả local

| Nhóm | Pass | Fail | Skip |
| --- | ---: | ---: | ---: |
| Unit · Candidate matcher, decision, dữ liệu đầu vào AI candidates | 48 | 0 | 0 |
| API · Reports, Cases, Candidate, Normal closeout và Swagger | 56 | 0 | 0 |
| SQL integration · Candidate receipt và Repair progress | 10 | 0 | 0 |

`dotnet build RoadGuardSystem.slnx --no-restore` và `dotnet format RoadGuardSystem.slnx --verify-no-changes --no-restore` đều qua. `git diff --check`, `Verify-LaneDiscovery.ps1` và `Verify-CiWorkflow.ps1` đều qua. Manifest API có 1.806 tên kỳ vọng và ca mới xuất hiện đúng một lần.

## Review và phạm vi xác minh

- Tự review lượt 1 đối chiếu quyền dự án, ảnh nguồn, mét WGS84, thứ tự phân trang và nghiệp vụ hoàn tất sửa. Luồng HTTP phát hiện Defect có thể vẫn `Open` khi nghĩa vụ sửa đã được Supervisor xác nhận. Guard dùng trạng thái nghĩa vụ sửa và giữ bộ lọc công bố Reporter hiện hành.
- Tự review lượt 2 đối chiếu phiên bản, request replay, Swagger, danh sách ca CI, phạm vi diff và tài liệu FE. Cursor đọc dữ liệu hiện tại theo từng trang. Ảnh bổ sung mới có thể đổi thứ tự giữa hai lần GET, nên FE tải lại trang đầu sau khi điều chỉnh ảnh hoặc Case.
- Review độc lập qua agent là đọc tĩnh. Sau review, đã bổ sung kiểm thử HTTP cho guard, trạng thái Case và cập nhật khai báo Swagger cho mã 409. Review của owner chờ ở bước duyệt.
- **NOT RUN** · Toàn bộ ma trận GitHub Actions, UI Web/Mobile, inference AI thật và Ubuntu. Commit ở local. Gói này dừng tại mốc duyệt tích hợp.

[Spec đã duyệt](../specs/2026-11-29-report-possible-matches-design.md) · [Kế hoạch B0–B8](../plans/2026-11-29-report-possible-matches.md) · [Hướng dẫn FE Web/Mobile](../../../deploy/fe-handoff/REPORT-POSSIBLE-MATCHES.md)
