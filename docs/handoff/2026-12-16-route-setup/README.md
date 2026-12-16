# RoadGuard R4 · Thiết lập tuyến và giao bay B6

> Bản B6.1 có [mẫu W32 riêng](../2026-12-17-b61/W32-4KM.json) kèm hạn giao. Mẫu bên dưới dành cho phiên bản trước B6.1.

Bổ sung cho gói FE Web và Mobile đợt 06. Phần này mô tả hợp đồng cho build có thiết lập tuyến R4 và chế độ `MISSION_POSITIONS`. API đợt 06 kiểm chặt trường lạ trong W32. Chỉ gửi planMode sau khi xác nhận môi trường có build hỗ trợ. Bản trước dùng kế hoạch dải đã cấu hình theo gói đợt 06. Khi QA trên môi trường tích hợp, ghi commit/build, dự án thử và kết quả thực tế vào phiếu nghiệm thu.

| Người đọc | Bắt đầu |
|---|---|
| Web PM và Supervisor | [Thiết lập tuyến và giao bay](WEB/R4-B6.md) |
| Mobile Operator | [Nhận chuyến và nộp video](MOBILE/R4-B6.md) |
| Cả hai team | [Quy tắc hai mép và ca nghiệm thu](QA-R4-B6.md) · [W32 mẫu 4 km](W32-4KM.json) |

Gói ZIP phát hành cho FE có `WEB/openapi.yaml`, `WEB/ui-flow.yaml`, `MOBILE/openapi.yaml` và `MOBILE/ui-flow.yaml` riêng. Dùng `operationId` để tra schema, mã lỗi và bước vận hành tương ứng. `M16` và `W33` là hai tên phía client cho cùng GET chi tiết, với payload theo vai trò.

**TARGET_CONFIRMED** · Một PM giao một Operator, mỗi chặng có thể yêu cầu nhiều vị trí quay, cả hai client vẽ hai mép đường mở. Nguồn quyết định và thiết kế nằm ở `planning/development/RC4-ROUTE-SETUP.md`.

**Đối chiếu hợp đồng** · `CrewTaskRoutesController` cung cấp thao tác R4 và W39. Đã đối chiếu DTO trong worktree nhánh anh, nền 98547def. `DroneMissionsController`, `DroneMissionOffer` và `DroneMissionRepository` cung cấp W32, phản hồi theo vai trò và bước nộp clip. Tài liệu này không ghi kết quả E2E giao diện hoặc xác nhận deploy.
