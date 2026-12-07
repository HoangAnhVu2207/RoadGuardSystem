# Kiểm tra GPS của video khảo sát và dữ liệu bắt buộc

**Nghiệp vụ đã chốt ngày 07/12/2026** · `TARGET_CONFIRMED`. Mã triển khai và kết quả kiểm thử theo [kế hoạch](../../docs/superpowers/plans/2026-12-07-drone-gps-supplement-and-validations.md#kết-quả-thực-hiện-và-tự-review). Trạng thái phát hành theo [nhật ký Backend](../../docs/RoadGuard-Backend-Official/CHANGELOG.md).

**Phụ trách** · Anh trên nhánh `anh`. Chuyển bản đã kiểm qua `develop` và `deploy` theo quy trình tích hợp. Phần GPS điều hướng Crew tại `31af52e1` do Huy phụ trách.

## Căn cứ

| Nhãn | Căn cứ |
| --- | --- |
| `TARGET_CONFIRMED` | Từ chối đưa cả clip vào AI nếu không có SRT GPS hợp lệ hoặc GPS mất ở bất kỳ đoạn nào. PM dùng luồng bay bổ sung hiện có và lặp lại đến khi đạt. Dùng APK hiện tại. Các quy tắc ảnh trước sửa, ngày bảo hành và hạn giao Crew áp dụng bên dưới. |
| `CURRENT_VERIFIED` | Đã đọc mã tại `origin/develop` `31af52e1d9cf767d20cc396d20685486094d69a2`. Lượt nộp ghi dataset và outbox ngay. Bộ điều phối có bước tách SRT nhưng có thể tạo job khi kết quả tách chưa đạt và gửi video khi gửi SRT thất bại. Worker hiện kiểm sidecar khi dựng kết quả. |
| `CURRENT_VERIFIED` | Đã kiểm cục bộ bộ bốn clip `DJI_0162` với bộ tách C# và AI thật ở 3 fps. 4.593 khung hình của bộ clip khớp GPS theo timeline nguồn. 578/578 khung hình lấy mẫu và 806/806 detection có GPS. Lượt tuần tự trên CPU khoảng 224 giây. Bộ kiểm thử nguyên mẫu từ chối clip thiếu SRT và các ca mất GPS 1 giây, 1 ms ở giữa, 1 ms ở cuối. |
| `CURRENT_VERIFIED` | Bản tích hợp đã qua kiểm thử cục bộ với SQL và MinIO cô lập, worker thật và ca clip hở GPS không tạo work item. Kiểm HTTP xác nhận payload Operator hiện hành, thông báo và các bước xử lý của PM. |
| `UNKNOWN` | Giao diện Web FE và ứng dụng Android trên thiết bị. Kết quả xác minh Ubuntu được ghi riêng trong nhật ký phát hành. |

Bằng chứng cục bộ nằm trong [thư mục kiểm tra DJI_0162](/E:/RoadGuardTestsTemp/dji0162-gps-gate-28efa380). Đường dẫn cố định của mã, test và fixture nằm trong [kế hoạch triển khai](../../docs/superpowers/plans/2026-12-07-drone-gps-supplement-and-validations.md).

## R1 · Video đủ GPS mới chạy AI

1. Operator upload video DJI gốc và nộp bằng API hiện hành. Khi tệp và yêu cầu nộp hợp lệ theo contract upload, API vẫn trả `201` và lưu dataset. Kiểm GPS chạy nền theo từng video sau khi nộp.
2. BE lấy tệp gốc đã `VERIFIED`, xác minh danh tính tệp và đọc SRT GPS trước khi tạo bản phát Web hoặc dùng bản phát làm đầu vào khác. Timeline lấy từ video stream đã chuẩn hóa về cùng mốc với SRT. Khoảng kiểm phủ bắt đầu tại thời điểm video phát được và kết thúc tại cuối stream. Áp dụng cách làm tròn đến mili giây của `AiWorkerCoordinates.TimestampMilliseconds` cho cận thời gian.
3. Dùng các khoảng GPS hợp lệ theo dạng `[start,end)`. Thiếu SRT, SRT không đọc được, GPS không hợp lệ hoặc có khoảng trống từ 1 ms trên timeline đã chuẩn hóa đều từ chối cả clip. Khoảng phủ GPS liên tục mới đủ điều kiện để tạo `ProcessingJob` và AI work item. Trong một dataset có cả clip đạt và clip lỗi, clip đạt vẫn chạy riêng.
4. AI đọc video gốc và sidecar SRT được BE ràng buộc với đúng clip. Worker phải xác minh đã nhận đúng sidecar trước lần gọi model đầu tiên. Detection của lượt mới phải nằm trong timeline hợp lệ và có GPS tại thời điểm frame. Vi phạm ở bước đọc kết quả là lỗi xử lý để điều tra hoặc thử lại. GPS từ SRT là tọa độ drone khi quay.
5. Timeout của FFmpeg, lỗi đọc kho tệp, thiếu metadata kỹ thuật hoặc lỗi gửi sidecar đi qua nhánh lỗi hệ thống, có thử lại giới hạn và lý do riêng. Chỉ lỗi đã xác định từ tệp nguồn mới yêu cầu bay bổ sung. Upload gốc, kết quả AI và quyết định cũ vẫn truy xuất được theo quyền hiện hành. Lượt chạy mới, kể cả chạy lại, áp dụng kiểm GPS. SRT rời đã ghép từ trước chỉ được dùng cho lượt mới nếu có bằng chứng đúng clip, checksum và căn chỉnh thời gian, đồng thời đạt cùng quy tắc phủ GPS. APK hiện tại tiếp tục nộp video theo quy trình hiện có.

### Phương án đọc trạng thái đề xuất

`GET /api/v1/datasets/{datasetId}` bổ sung `videoGpsChecks` theo `videoFileId`. Danh sách rỗng biểu thị dataset lịch sử chưa có thông tin kiểm tra. Trạng thái kiểm tra độc lập với `integrityStatus`, `telemetryStatus` và trạng thái AI đã có. Giữ phân quyền của API đọc dataset. Web tải lại khi kiểm tra còn chạy. Giá trị `ETag` phục vụ điều kiện ghi tiếp tục là version dataset theo contract hiện hành.

| `status` đề xuất | Ví dụ `reasonCode` | Cách Web sử dụng |
| --- | --- | --- |
| `PENDING` | `null` | Hiện **Đang kiểm tra GPS**. |
| `PASSED` | `null` | Hiện GPS đạt và đọc tiến trình AI theo API hiện có. |
| `SUPPLEMENT_REQUIRED` | `NO_SUBTITLE_STREAM`, `INVALID_TELEMETRY`, `GPS_COVERAGE_GAP` | Hiện **Cần bay bổ sung** ở lượt đang xử lý. |
| `SYSTEM_RETRY` | `SRT_CHECK_RETRY` | Hiện **Đang thử lại**. |
| `SYSTEM_ERROR` | `SRT_CHECK_FAILED` | Hiện lỗi xử lý và mã tham chiếu để tra cứu. |

`PASSED` áp dụng cho kết quả kiểm nguồn. Lỗi truyền SRT hoặc suy luận sau khi đã tạo job hợp lệ dùng trạng thái xử lý AI hiện hành và lý do kỹ thuật. Phản hồi lỗi không tiết lộ đường dẫn spool, URL có chữ ký, credentials hoặc nội dung SRT thô.

## R2 · PM yêu cầu bay bổ sung đến khi đạt

- PM thấy lý do ở clip lỗi. Dùng nút **Yêu cầu bay bổ sung** của Web, gọi `POST /api/v1/survey-tasks/{taskId}/supplements` với `If-Match` và `Idempotency-Key`. Giữ phạm vi tuyến, tập phân đoạn, danh sách đoạn và dải của phần phải bay lại. Khi dataset chưa chỉ được phạm vi đến từng clip, dùng phạm vi đã lưu của lượt nộp. Web có thể điền sẵn Operator đang được giao và lý do để PM kiểm tra.
- Operator nhận nhiệm vụ qua thông báo `survey.task.supplement_requested.v1` và danh sách nhiệm vụ hiện có. Lượt bổ sung dùng cùng quy trình nhận nhiệm vụ, upload và nộp. Nếu clip vẫn lỗi, PM yêu cầu từ lượt bổ sung vừa lỗi. Nếu đạt, AI xử lý và PM tiếp tục bước duyệt khảo sát hiện hành khi quy trình cần.
- Mỗi vòng GPS của cùng nhánh và phạm vi có tối đa một nhiệm vụ bổ sung đang mở. Retry cùng request trả đúng nhiệm vụ cũ. Yêu cầu đồng thời cũng chỉ tạo một nhiệm vụ và một thông báo. Web mở đúng nhánh đang xử lý qua API nhiệm vụ hiện hành hoặc thông tin bổ sung tối thiểu vào API đọc nếu các liên kết hiện có chưa đủ.
- Dataset nguồn khi chưa có kết quả kiểm tra hoặc đã lỗi GPS không thể được dùng để xác nhận đủ bằng chứng, chọn baseline hoặc đóng phạm vi liên quan. Bằng chứng phải đến từ dataset đạt ở đúng nhánh và đúng phạm vi. Khi lượt bổ sung đạt và các điều kiện đóng hiện hành được đáp ứng, các lượt lỗi đã được thay thế không còn chặn đóng phạm vi đó. Các lượt lỗi vẫn đọc được trong lịch sử. Nhánh khác, phạm vi khác hoặc lượt bổ sung mới chỉ được tạo không làm mất yêu cầu bay lại.
- Quyết định và baseline lịch sử đã lưu tiếp tục có hiệu lực. Dataset lịch sử chưa có trạng thái kiểm GPS được phân biệt với dataset mới đang `PENDING`. Khi dùng lại dữ liệu lịch sử để tạo lượt AI mới, kiểm theo R1.
- Web PM cần trạng thái và cách mở lượt hiện tại. Mobile dùng APK, endpoint upload và contract thông báo đang dùng. Kiểm thử cơ chế thông báo, nhận nhiệm vụ và nộp lần hai bằng APK hiện tại là tiêu chí nghiệm thu.

## R3 · Ảnh trước sửa khi PM tạo khiếm khuyết từ phát hiện của Crew

| Tình huống | Kết quả |
| --- | --- |
| `KEEP_NEW` với ít nhất một ảnh `BEFORE` đã `VERIFIED`, đúng dự án, đúng phát hiện và thuộc lần nộp mới nhất | Tiếp tục các điều kiện duyệt hiện hành. |
| Thiếu ảnh đủ điều kiện | `409 field_observation_before_photo_required`. Hồ sơ giữ `PENDING_PM`. Không phát sinh Defect hoặc quyết định. |
| Crew nộp thiếu ảnh, GPS hoặc số đo | Tiếp tục nhận hồ sơ theo trạng thái và lý do hiện hành. |
| `LINK_EXISTING`, `REJECT`, `REQUEST_SUPPLEMENT`, Fast Track đủ điều kiện riêng | Dùng các điều kiện của thao tác tương ứng. |

Web hiển thị lỗi tại **Tạo khiếm khuyết** và giữ thao tác **Yêu cầu bổ sung**.

## R4 · Ngày hết bảo hành và lịch khảo sát

- `POST /api/v1/projects` bắt buộc `warrantyEndDate` ở payload hiện hành hoặc `endDate` ở payload cũ. Thiếu hoặc `null` trả `400` kèm đúng tên trường. Ngày hết trước ngày bàn giao trả `422 warranty_dates_invalid`. Nếu ngày kết thúc dự án trước ngày bắt đầu dự án, API có thể trả `422 project_dates_invalid` ở `endDate` trước khi kiểm bảo hành. Ngày hết bảo hành trùng ngày bàn giao hợp lệ nếu nhập rõ.
- Lịch lặp hằng tuần hoặc hằng tháng sinh lượt trong cửa sổ bảo hành. Kiểm cả giờ bắt đầu và kết thúc của lượt theo quy tắc lập lịch hiện hành. Lượt có ngày ngoài cửa sổ khi tạo hoặc dời lịch bị từ chối. Dự án đã lưu tiếp tục dùng ngày bảo hành đã lưu.
- Web đánh dấu ngày hết bảo hành là bắt buộc, hiển thị lỗi theo trường và dùng lỗi lịch hiện hành cho lượt nằm ngoài cửa sổ.

## R5 · Hạn hoàn thành khi PM giao Crew

- Khi PM tạo hoặc giao việc đo đạc mới có đặt hạn hoặc tạo/giao nhiệm vụ sửa Normal hay Fast Track có đặt hạn, `dueAt` phải lớn hơn thời điểm server nhận request. So sánh theo UTC. Hạn bằng hoặc trước thời điểm nhận trả `422 due_at_must_be_future` kèm `dueAt` hoặc `task.dueAt` theo payload. Giữ validation hiện hành cho thiếu trường hoặc sai định dạng.
- Đổi Crew với hạn cũ, nộp từ cache offline và phát lại đúng một yêu cầu thành công bằng cùng khóa idempotency tiếp tục theo contract hiện hành. Việc bay bổ sung sử dụng quy tắc thời hạn của luồng khảo sát.
- Web giữ dữ liệu form và hiện lỗi tại ô hạn. Web hiển thị giờ Việt Nam.

## Phạm vi ghi và triển khai

- `PROPOSED` · Lưu một kết quả kiểm theo cặp dataset và video nguồn. Tận dụng outbox đang có để quét. Khóa theo dataset khi xác nhận clip đạt và tạo job. Lưu trạng thái, lý do, danh tính nguồn, danh tính SRT và dữ liệu thử lại đủ để khôi phục sau restart. Khóa và chuyển trạng thái cùng giao dịch với các ghi nghiệp vụ phụ thuộc. Dùng migration cộng thêm nếu cần bảng kết quả và kiểm trạng thái của các job chuyển tiếp khi nâng bản.
- Mỗi file dùng chung có đúng một người ghi. Căn cứ `AGENTS.md` hiện tại, phần EF model, migration, snapshot, đăng ký và contract dùng chung chuyển qua người được phân công trước lúc sửa. Ghi đơn vị tích hợp tương ứng trong bản PR ngắn.
- Ngưỡng nghiệm thu trên local gồm 4 clip thật, các clip hỏng, bộ trộn clip đạt và lỗi, một lỗi hệ thống có retry, hai lượt bổ sung liên tiếp, phân quyền, replay, kiểm ba validation và APK hiện tại. Ghi số job, số lần worker gọi model, số detection có GPS và thời gian của từng clip.
- Sau nghiệm thu local và hai lượt tự review, kiểm CI theo từng SHA qua `anh`, `develop` và `deploy`. Ubuntu theo quy trình release đã duyệt, backup trên HDD và smoke có kiểm API công khai. Bàn giao FE theo màn hình, API, mã lỗi, bằng chứng và phần xác minh thực tế. Cập nhật trang Knowledge Space liên quan bằng thông tin hiện hành, đưa mốc thay đổi và bằng chứng vào log riêng.
