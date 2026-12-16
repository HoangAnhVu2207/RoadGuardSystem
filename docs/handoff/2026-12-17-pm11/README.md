> Đợt PM12 · Xem [thay đổi Web, Mobile và QA](PM12.md) trước khi dùng phần PM11 dưới đây.

# RoadGuard PM11 · Bàn giao đo nhiều lỗi và sự cố Fast Track

Dành cho Web PM, Mobile Crew và QA. Áp dụng cho build BE có PM11 trên nhánh `anh`, nền `2e57a3e2`. Dùng cùng gói đợt 06 Web `4.1.0-fe-handoff.4+pm06` và [bản cập nhật tuyến R4/B6 ngày 16/12](../2026-12-16-route-setup/README.md). Các file dưới đây bổ sung những API chịu tác động của PM11. Giữ nguyên mã `operationId` đã có và tra phần còn lại trong gói đợt 06.

| Team | Tài liệu theo chức năng | Hợp đồng PM11 | Luồng màn hình |
| --- | --- | --- | --- |
| Web | [Web API index](WEB/API-INDEX.md) | [Web OpenAPI](WEB/openapi.yaml) | [Web UI flow](WEB/ui-flow.yaml) |
| Mobile | [Mobile API index](MOBILE/API-INDEX.md) | [Mobile OpenAPI](MOBILE/openapi.yaml) | [Mobile UI flow](MOBILE/ui-flow.yaml) |
| QA | [Kịch bản nghiệp vụ và lỗi](QA.md) | [Đặc tả BE](../../superpowers/specs/2026-12-17-pm11-crew.md) | [Kế hoạch implement và test](../../superpowers/plans/2026-12-17-pm11-crew.md) |

### Gói gửi đội FE

- Web PM và Supervisor bắt đầu từ [hướng dẫn tích hợp đầy đủ](BAN-GIAO-WEB-PM-SUPERVISOR.md). File này bao quát chênh lệch kể từ `4.1.0-fe-handoff.4+pm06`.
- Mobile đang dùng `ROADGUARD-WEB-MOBILE-DOT-06-IMPLEMENT` đọc trước [R4/B6](../2026-12-16-route-setup/MOBILE/R4-B6.md) và [PM11 Mobile](MOBILE/API-INDEX.md). Cả hai dùng [kịch bản cho năm vai trò](QA-TAT-CA-VAI-TRO.md) khi tích hợp.

### Cách tích hợp

- Dựng mock từ OpenAPI và đi qua các ca ở `QA.md` trước khi nối server. Ghi build BE, loại client, dự án thử, vai trò và mã hồi đáp cho mỗi lần thử thật.
- Web xử lý lỗi W19/W20 theo `issues[].section`, `field`, `reason` và `defectId` nếu có. Giữ nguyên nháp và các dòng PM đã chọn khi giao thất bại. Chỉ đổi danh sách sau khi PM xem lại.
- Mobile lấy quy tắc từ M05 theo snapshot, dùng M08 để đối soát kết quả và dùng riêng phiên bản sự cố cho các thao tác xác minh. Thử cả phân công cũ có `measurementRules` rỗng theo nghĩa null hoặc vắng trường, và phân công mới có bộ quy tắc.
- Khi cập nhật `AGENTS.md` của FE, ghi nguồn hợp đồng ưu tiên, quy tắc ổn định `operationId`, thứ tự M05 → M06 → M03, chống đoán lỗi bằng tên/GPS và phân biệt kết quả mock với API/thiết bị thật.
- Với môi trường mới, áp dụng SQL bổ sung PM11 qua bộ nâng cấp RC4 trước khi bật phần sự cố. Cần kiểm Mobile đã đọc được `measurementRules` trước khi PM giao nhiệm vụ mới cho thiết bị. Xóa dữ liệu hay đặt lại DB không nằm trong quy trình nâng cấp này. [SQL bổ sung](../../../planning/development/RC4-PM11.schema.sql)
