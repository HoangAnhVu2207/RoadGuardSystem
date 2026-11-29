# Đối chiếu phản ánh cho PM trên Web và Mobile

## Tìm phản ánh có thể cùng sự việc

| Việc cần làm | API |
| --- | --- |
| Đọc nội dung và chọn ảnh nguồn đang thuộc Case | `GET /api/v1/cases/{caseId}/reports` |
| Tìm phản ánh có thể cùng sự việc | `GET /api/v1/projects/{projectId}/reports/{reportId}/possible-matches?evidenceId={evidenceId}&limit=20` |
| Đọc báo cáo ứng viên và ảnh để so sánh | `GET /api/v1/cases/{candidateCaseId}/reports`, sau đó tải `contentPath` của ảnh ứng viên |
| Gom hai phản ánh sau khi PM đối chiếu | `POST /api/v1/cases/{targetCaseId}/report-links` |

Web dùng cookie phiên HTTPS và `credentials: "include"`. Mobile dùng Bearer token. GET danh sách ứng viên chỉ dành cho PM đang phụ trách dự án và trả `Cache-Control: no-store`. Với Web, dùng cơ chế CSRF hiện có khi gửi POST.

Truyền `evidenceId` của ảnh gốc hoặc ảnh bổ sung mà PM đang xem. BE đo khoảng cách WGS84 giữa hai vị trí chụp và chọn ảnh gần nhất của mỗi phản ánh. BE quản lý bán kính mặc định **100 m**, trả giá trị trong `radiusMeters` và cung cấp `distanceMeters` để FE hiển thị. GPS lấy từ metadata `CAPTURE` hoặc `EXIF` của ảnh đã xác minh. Tọa độ này mô tả vị trí chụp và dùng để gợi ý đối chiếu. Với GPS thiếu, không hợp lệ hoặc nhập tay, FE cho PM đối chiếu thủ công. `accuracyMeters: null` nghĩa là chưa có độ chính xác. Accuracy được hiển thị để PM tham khảo. Ngưỡng tìm ứng viên dùng khoảng cách giữa hai tọa độ.

Ví dụ trang có một ứng viên. Các ID là dữ liệu minh họa.

```json
{
  "source": {
    "reportId": "11111111-1111-1111-1111-111111111111",
    "caseId": "22222222-2222-2222-2222-222222222222",
    "evidenceId": "33333333-3333-3333-3333-333333333333",
    "submittedAt": "2026-11-29T01:00:00Z",
    "latitude": 10.5,
    "longitude": 106.25,
    "accuracyMeters": 5,
    "reasonCodes": []
  },
  "locationStatus": "GPS_AVAILABLE",
  "radiusMeters": 100,
  "algorithmVersion": "report-match-v1",
  "items": [
    {
      "reportId": "44444444-4444-4444-4444-444444444444",
      "caseId": "55555555-5555-5555-5555-555555555555",
      "evidenceId": "66666666-6666-6666-6666-666666666666",
      "submittedAt": "2026-11-29T01:00:30Z",
      "latitude": 10.5001,
      "longitude": 106.25,
      "accuracyMeters": null,
      "distanceMeters": 11.1,
      "timeDeltaSeconds": 30,
      "relationship": "POSSIBLE_SAME_INCIDENT",
      "reasonCodes": ["WITHIN_RADIUS", "ACCURACY_UNAVAILABLE"]
    }
  ],
  "nextCursor": null
}
```

- Dùng nhãn **Có thể cùng sự việc**. Cho PM so sánh ảnh, mô tả, khoảng cách và thời điểm gửi. `timeDeltaSeconds` là độ chênh tuyệt đối giữa thời điểm BE nhận hai phản ánh.
- `GPS_MISSING` trả 200, `items: []` và tọa độ nguồn `null`. Hiện **Ảnh này thiếu GPS phù hợp để tìm phản ánh gần**. Khi có GPS nhưng trang đầu rỗng, hiện **Chưa tìm thấy phản ánh gần** và cho PM tiếp tục đối chiếu thủ công.
- `limit` nhận 1–50, mặc định 20. Dùng `nextCursor` với cùng dự án, ảnh, PM và limit đến khi giá trị là `null`. BE sắp xếp theo khoảng cách, thời gian và ID. Mỗi trang đọc dữ liệu hiện tại. Ảnh mới có thể đưa một ứng viên lên trước vị trí phân trang đang mở. Tải lại từ trang đầu sau khi thay đổi ảnh, gom hoặc tách Case.
- Mở đúng `reportId/evidenceId` trong Case của ứng viên. Tải ảnh qua API được xác thực. Đọc [Case Report details](CASE-REPORT-DETAILS.md) để lấy `contentPath` và xử lý lỗi ảnh. Nếu lịch sử liên kết thay đổi, tải lại danh sách.
- Khi hai phản ánh cùng `caseId`, FE hiện **Đã cùng hồ sơ** và kết thúc bước gom.
- Khi PM xác nhận cùng sự việc, đọc `GET /api/v1/cases/{targetCaseId}` và chi tiết các Case nguồn. Gửi `If-Match` từ ETag Case đích, `Idempotency-Key` và body gồm `reportIds`, `sourceCaseVersions` (map từ ID Case nguồn đến `version` vừa đọc) và `reason`. Case nguồn đã chuyển hết phản ánh có thể sang trạng thái `Linked`. Các phản ánh và lịch sử liên kết được giữ. Kết luận nghiệp vụ, nhiệm vụ sửa và công bố tiếp tục qua các luồng riêng.

## Đối chiếu phản ánh với khiếm khuyết đã có

1. Gọi `GET /api/v1/projects/{projectId}/candidates?sourceKind=REPORT&sourceId={reportId}`. Tìm rộng hơn bằng `expand=true` theo quy trình đối chiếu thủ công. Đọc danh sách, các phiên bản và bằng chứng từ contract hiện tại. [Contract Candidate REPORT](WEB-B-READ-CONTRACTS.md).
2. Gọi `POST /api/v1/projects/{projectId}/candidate-decisions` với `Idempotency-Key`, `sourceKind: "REPORT"`, `sourceId`, `sourceVersion`, `geometryVersion`, `decision` và `reason`. Khi chọn `LINK_EXISTING`, gửi thêm `targetDefectId` và `targetVersion` đang hiển thị. Khi PM ghi nhận lỗi khác, dùng `KEEP_NEW` cùng `classification` theo API hiện có. Chưa đủ căn cứ thì giữ màn hình ở trạng thái đối chiếu.
3. `LINK_EXISTING` thành công ghi quan hệ nguồn và quyết định PM. Đọc lại quyết định qua `GET /api/v1/projects/{projectId}/candidate-decisions/{decisionId}`. Gửi lại cùng key và cùng payload nếu cần khôi phục phản hồi sau lỗi mạng. Khi PM đổi lựa chọn hoặc dữ liệu sau khi làm mới, dùng key mới. [API quyết định Candidate](FE-API-COOKBOOK.md#api-059--post-apiv1projectsprojectidcandidate-decisions).

## Lỗi FE cần xử lý

| HTTP / code | Hiển thị hoặc xử lý |
| --- | --- |
| 400 `validation_error` | Kiểm tra ảnh và tham số. Với cursor lỗi, bắt đầu lại từ trang đầu. |
| 401 | Yêu cầu đăng nhập lại. |
| 403 `access_forbidden` | Tài khoản hiện tại thiếu quyền xử lý dự án. |
| 404 `not_found` | Tải lại Case và ảnh hiện hành. |
| 409 `candidate_stale` | Tải lại dữ liệu và bỏ các cursor đã giữ. |
| 412 `concurrency_conflict` khi ghi | Tải lại Case hoặc Candidate và xin PM xác nhận lại dữ liệu mới. |
| 409 `repaired_defect_requires_recurrence_review` | Hiện **Lỗi này đã được xác nhận sửa xong. Kiểm tra đây là sự việc cũ hay hư hỏng tái phát.** Giữ phản ánh để PM đối chiếu tiếp. |

Swagger hiện hành nằm ở `/swagger/v1/swagger.json` khi chạy BE ở môi trường Development. Tích hợp Web và Mobile cần kiểm thử trên môi trường đã cập nhật BE.
