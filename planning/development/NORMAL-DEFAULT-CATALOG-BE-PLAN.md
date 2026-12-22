# Plan BE – catalog mặc định cho lô NORMAL

## Mục tiêu

Cho phép project chưa có catalog riêng đọc `NormalRepairLots:DefaultOptions` qua contract NORMAL hiện có. Giữ catalog riêng, phân quyền và toàn bộ luồng preview, trình, duyệt và giao Crew.

## Quyết định triển khai

- Chọn nguồn catalog trước, lọc hiệu lực sau.
- Catalog riêng không rỗng luôn được ưu tiên.
- Catalog riêng rỗng được coi là chưa cấu hình và fallback sang mặc định.
- Catalog riêng có bản ghi nhưng không còn hiệu lực không fallback.
- Không trộn hai nguồn.
- Không thay đổi API, DTO, migration hoặc quyền.
- Tất cả bước dùng chung hàm chọn catalog hiện có.

## Các bước

| Bước | Nội dung | Trạng thái |
|---|---|---|
| M0 | Đối chiếu source và contract NORMAL | Hoàn tất |
| M1 | Thêm fallback `DefaultOptions` vào resolver dùng chung | Hoàn tất |
| M2 | Thêm HTTP test fallback và ưu tiên catalog riêng | Hoàn tất |
| M3 | Build, format và diff check | Hoàn tất |
| M4 | Chạy SQL/MinIO cô lập N01–N12 | Hai test HTTP cô lập cho fallback/ưu tiên catalog đạt 2/2; chưa chạy full N01–N12 hoặc MinIO |
| M5 | Chốt mã phương án, nhãn và checklist nghiệp vụ | Hoàn tất ở mức bộ demo do task tự chốt |
| M6 | Cấu hình môi trường, backup và rollout Ubuntu | Chưa thực hiện |

## Điều kiện trước rollout

Bộ demo local dùng `CARRIAGEWAY`/`RESURFACE`/`v1` cho sáu defect code `OBLIQUE_CRACK`, `TRANSVERSE_CRACK`, `REPAIR_PATCH`, `LONGITUDINAL_CRACK`, `ALLIGATOR_CRACK` và `POTHOLE`, version `normal-default-v1`, hiệu lực 2020–2099 UTC. Đây là quyết định để kiểm thử, không phải phê duyệt catalog production.

## Rollback

Xóa hoặc vô hiệu hóa `NormalRepairLots:DefaultOptions` trong cấu hình. Catalog riêng của project vẫn giữ nguyên. Không cần migration hoặc rollback schema.
