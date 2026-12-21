# Web PM — Hàng chờ gợi ý phản ánh có thể trùng

**Bản bàn giao BE local.** API mới là `listReportLinkSuggestions`. Feature `Features:ReportDuplicateReviewEnabled` mặc định tắt, cần migration `20261220191419_ReportDuplicateReview` và bật cờ ở môi trường kiểm thử đã được cấp. Ubuntu chưa nhận bản này. Không có yêu cầu sửa Mobile hoặc đổi cách Reporter gửi phản ánh.

## Màn cần nối

Đặt mục **Nghi trùng – chờ duyệt** trong Hộp thư tiếp nhận/AI Review của PM, sau khi chọn dự án. Tận dụng modal so sánh ảnh, danh sách **Có thể cùng sự việc**, checkbox và nút liên kết hiện có. Hộp thư gọi GET ngay khi mở; PM không cần chọn ảnh để bắt đầu dò.

| Bước | API | Cách dùng |
| --- | --- | --- |
| Đọc gợi ý tự dò | `GET /api/v1/projects/{projectId}/report-link-suggestions?limit=20` | Dữ liệu pending của đúng một dự án, chỉ PM có quyền hiện hành. |
| Đọc hai phản ánh | `GET /api/v1/cases/{caseId}/reports` | Dùng riêng Case ID của từng vế. Tìm đúng Report ID và Evidence ID trong ảnh gốc hoặc bổ sung. |
| Đọc ảnh đối chiếu | `GET {contentPath}` | Dùng path API trả từ chi tiết Case. Ảnh private, gửi Web cookie; không tạo signed URL hoặc ghi cache public. |
| Dò thủ công khi cần | `GET /api/v1/projects/{projectId}/reports/{reportId}/possible-matches?evidenceId=...` | Giữ flow đã có. Cờ hàng chờ không ảnh hưởng endpoint này. |
| Ghi liên kết | `POST /api/v1/cases/{targetCaseId}/report-links` | Gửi đúng các Report đã tick vào một Case đích. Không có API approve mới. |

## Hợp đồng GET hàng chờ

Web dùng cùng API client phiên cookie và `credentials: include`. GET không cần CSRF. `limit` 1–50, mặc định 20. Trang có `nextCursor` thì tải trang sau với đúng project và limit; không giải mã cursor. Cache trên UI tách theo tài khoản/phiên và dự án, xóa selection khi đổi dự án hoặc phiên hết hiệu lực.

    {
      "items": [{
        "suggestionId": "00000000-0000-4000-8000-000000000010",
        "source": {
          "reportId": "00000000-0000-4000-8000-000000000011",
          "caseId": "00000000-0000-4000-8000-000000000012",
          "evidenceId": "00000000-0000-4000-8000-000000000013",
          "caseVersion": "AAAAAAAABAA=",
          "reportVersion": "AAAAAAAABAE="
        },
        "candidate": {
          "reportId": "00000000-0000-4000-8000-000000000021",
          "caseId": "00000000-0000-4000-8000-000000000022",
          "evidenceId": "00000000-0000-4000-8000-000000000023",
          "caseVersion": "AAAAAAAABAI=",
          "reportVersion": "AAAAAAAABAM="
        },
        "distanceMeters": 11.1,
        "timeDeltaSeconds": 30,
        "radiusMeters": 100,
        "reasonCodes": ["WITHIN_RADIUS"],
        "relationship": "POSSIBLE_SAME_INCIDENT",
        "algorithmVersion": "report-match-v1",
        "createdAt": "2026-12-20T10:30:00Z"
      }],
      "nextCursor": null
    }

Số liệu và UUID là ví dụ. Hai vế chỉ thể hiện hướng dò và ảnh được chọn để so. PM quyết định Case nào là đích; khi kết quả được làm mới, hướng hai vế có thể đổi. `suggestionId` chỉ dùng cho row UI, không thay Report ID hoặc Case ID. Một cặp được gộp A↔B; hai cặp có một Report chung chưa chứng minh cả ba phản ánh cùng sự việc.

Hiện nhãn **Có thể cùng sự việc** kèm khoảng cách giữa vị trí chụp và độ chênh thời điểm BE nhận phản ánh. Không coi khoảng cách là phần trăm trùng hoặc GPS là điểm hư hỏng đã xác minh. `ACCURACY_UNAVAILABLE` là ảnh đối chiếu chưa có độ chính xác. `items: []` hiển thị **Chưa có gợi ý chờ duyệt**. Hàng chờ không backfill dữ liệu cũ; trong demo phải tạo/gán dự án hoặc bổ sung ảnh đúng quy trình sau khi bật cờ. Worker chạy bất đồng bộ; FE có thể làm mới thủ công hoặc refetch theo nhịp polling chuẩn của app khi màn đang mở.

## Duyệt và đối soát

1. Trình bày ảnh + mô tả hai bên bằng API Case. Chỉ mở ảnh đúng Evidence ID mà gợi ý trả; nếu ảnh hoặc Case đã đổi, tải lại từ trang đầu. Checkbox mặc định rỗng. Bỏ tick chỉ bỏ lựa chọn trong UI, chưa có hành động “Không trùng” lưu vĩnh viễn.
2. Chọn Case đích rõ ràng, lấy các Report cần chuyển từ những dòng được tick, loại trùng ID. Đọc lại Case đích và Case nguồn qua `GET /api/v1/cases/{caseId}`. Đọc lại gợi ý/chi tiết Report và đối chiếu Case/Evidence/Report version với dữ liệu PM đã xem. Nếu pin đổi hoặc gợi ý biến mất, bỏ lựa chọn liên quan và yêu cầu PM so lại. Đổi đích thì reset selection.
3. Gửi `If-Match` bằng ETag mạnh hiện hành của Case đích, `Idempotency-Key` và token CSRF đúng phiên. Map `sourceCaseVersions` chứa từng Case nguồn và version hiện hành. Một request chỉ có một đích. Ví dụ:

       {
         "reportIds": ["00000000-0000-4000-8000-000000000021"],
         "sourceCaseVersions": {
           "00000000-0000-4000-8000-000000000022": "AAAAAAAABAI="
         },
         "reason": "PM đã đối chiếu hai ảnh, cùng vị trí và dấu hiệu"
       }

4. Sau 200, đọc lại hàng chờ và chi tiết Case. Hai Report đã cùng Case biến mất khỏi pending theo link thực. Mục bỏ tick không bị chuyển. Không cần gửi thêm lệnh “đánh dấu đã duyệt”. Với lỗi mạng chưa rõ kết quả, đối soát/retry cùng key và payload. Khi PM đổi payload sau lần đọc mới thì dùng key mới.
5. Lệnh link kiểm Case version và Report đang thuộc Case nguồn. Queue không tạo thêm quyền ghi và không mở một transaction mới để khóa pin từng ảnh trong lúc PM xem.

| Kết quả | UI |
| --- | --- |
| 400 `validation_error` | Reset cursor không hợp lệ; với lệnh ghi kiểm đủ reason, ID, ETag và source versions. |
| 401 | Đăng nhập lại, xóa cache và selection phiên cũ. |
| 403 `access_forbidden` / `csrf_failed` | Kiểm vai trò/phạm vi dự án hoặc làm mới CSRF đúng phiên. |
| 404 `feature_disabled` | Môi trường chưa bật hàng chờ. Giữ màn dò thủ công. |
| 404 của chi tiết | Report/ảnh không còn truy cập trong Case hiện tại. Bỏ selection và đọc lại. |
| 409 state/scope/key conflict hoặc 412 version cũ | Đọc lại Case/hàng chờ, để PM xác nhận lại. Không tự chuyển sang một Case đích khác. |

## Checklist demo

- Gửi A, B có ảnh đã xác minh GPS gần nhau và C gần nhưng là lỗi khác. Phân tuyến ba hồ sơ vào cùng dự án.
- PM mở hàng chờ và thấy gợi ý trước khi mở bất kỳ chi tiết nào. So ảnh rồi chỉ chọn B vào Case của A. Sau 200, kiểm A và B cùng Case, C giữ Case hiện tại.
- Dùng Report thiếu GPS để thấy không có gợi ý tự động cho nó; bổ sung ảnh Verified có GPS qua workflow để tạo gợi ý sau khi worker xử lý.
- Dùng PM ngoài dự án để kiểm 403, flag tắt để kiểm fallback thủ công. Không nghiệm thu browser hoặc Mobile dựa trên test BE.

Kèm theo [OpenAPI](openapi.json), [HTTP requests](REPORT-DUPLICATE-REVIEW.http), [Postman](REPORT-DUPLICATE-REVIEW.postman_collection.json) và [luồng đối chiếu cũ](REPORT-POSSIBLE-MATCHES.md).
