# Web handoff – catalog mặc định cho lô NORMAL

## Trạng thái BE

BE đã bổ sung khả năng đọc catalog mặc định qua khóa cấu hình:

```text
NormalRepairLots:DefaultOptions
```

Trong source local, bộ mặc định dùng cho demo đã được chốt thống nhất cho sáu mã hư hỏng hiện có. Đây là quyết định kỹ thuật phục vụ dữ liệu test, chưa phải bảng giá hay định mức nghiệp vụ production:

| defectTypeCode | roadPart | methodCode | checklistVersion | version |
|---|---|---|---|---|
| `OBLIQUE_CRACK` | `CARRIAGEWAY` | `RESURFACE` | `v1` | `normal-default-v1` |
| `TRANSVERSE_CRACK` | `CARRIAGEWAY` | `RESURFACE` | `v1` | `normal-default-v1` |
| `REPAIR_PATCH` | `CARRIAGEWAY` | `RESURFACE` | `v1` | `normal-default-v1` |
| `LONGITUDINAL_CRACK` | `CARRIAGEWAY` | `RESURFACE` | `v1` | `normal-default-v1` |
| `ALLIGATOR_CRACK` | `CARRIAGEWAY` | `RESURFACE` | `v1` | `normal-default-v1` |
| `POTHOLE` | `CARRIAGEWAY` | `RESURFACE` | `v1` | `normal-default-v1` |

Nhãn hiển thị tương ứng là `Phần xe chạy` và `Tái tạo lớp mặt`. Hiệu lực cấu hình local là từ `2020-01-01T00:00:00Z` đến trước `2099-01-01T00:00:00Z`. Khi đưa lên môi trường thật, cần thay bằng catalog được chủ sở hữu nghiệp vụ phê duyệt.

### Ý nghĩa hai trường version

- `checklistVersion: "v1"` là phiên bản bảng kiểm gắn với từng phương án. Giá trị này theo convention `v1` đang xuất hiện trong source và test hiện hữu, chưa phải nội dung chi tiết của bảng kiểm.
- `version: "normal-default-v1"` là mã revision của cả bộ catalog mặc định để FE và BE nhận diện snapshot. Đây là mã kỹ thuật được chốt cho demo, không lấy từ catalog production.
- FE chỉ hiển thị hoặc gửi lại đúng giá trị BE trả về. FE không tự sửa, tự tăng version hoặc suy ra checklist khác.

API và DTO không thay đổi:

```http
GET /api/v1/projects/{projectId}/normal-repair-options
```

## Quy tắc chọn catalog

BE chọn một nguồn trước, sau đó mới lọc bản ghi hợp lệ theo thời gian UTC.

1. Project có `NormalRepairLots:Projects:{projectId}:Options` không rỗng thì chỉ dùng catalog riêng.
2. Project không có catalog riêng hoặc catalog riêng là mảng rỗng thì dùng `NormalRepairLots:DefaultOptions`.
3. Không trộn catalog riêng với catalog mặc định.
4. Catalog riêng có dữ liệu nhưng tất cả bản ghi hết hiệu lực thì không tự chuyển sang mặc định.
5. Không có bản ghi dùng được thì GET trả `[]` và preview tiếp tục trả `CATALOG_UNAVAILABLE` khi phương án cần catalog.

Catalog được dùng chung tại các bước GET, preview, trình lô, SUP duyệt và PM giao Crew. BE kiểm tra lại option đã pin khi approve và dispatch.

## Web không cần thay đổi contract

Web tiếp tục dùng luồng cũ:

```text
GET normal-repair-options
→ POST normal-repair-lots/preview
→ POST normal-repair-lots
→ POST normal-repair-lots/{lotId}/approve
→ POST normal-repair-lots/{lotId}/dispatches
```

Web không được hardcode catalog, không lấy catalog của project khác và không tự đổi `[]` thành lựa chọn mặc định.

Khi GET trả `[]`, hiển thị trạng thái chưa có phương án hiệu lực và chờ BE cấu hình. Khi preview trả `blockingReasons`, giữ nguyên mã lỗi từ BE.

## Dạng cấu hình

Mỗi phần tử là `NormalLotOption` và phải có đầy đủ:

```json
{
  "roadPart": "<code>",
  "roadPartLabel": "<label>",
  "methodCode": "<code>",
  "methodLabel": "<label>",
  "defectTypeCode": "<defect-code>",
  "checklistVersion": "<version>",
  "version": "<catalog-version>",
  "effectiveFrom": "<UTC datetime>",
  "effectiveTo": "<UTC datetime>"
}
```

Giá trị ở bảng trên là bộ mặc định demo do task này tự chốt để unblock kiểm thử. Không coi chúng là định mức hoặc căn cứ nghiệm thu nếu chưa có xác nhận nghiệp vụ.

## Kiểm tra Web

- Kiểm project mới không có catalog riêng, GET phải nhận catalog mặc định sau khi môi trường được cấu hình.
- Kiểm project có catalog riêng, response không được lẫn catalog mặc định.
- Kiểm catalog riêng hết hạn, BE không tự fallback.
- Kiểm preview và dispatch vẫn chặn khi option đã hết hiệu lực hoặc bị thay đổi.
- Giữ nguyên quyền PM/SUP, CSRF, `Idempotency-Key`, `If-Match`, `previewHash` và `blockingReasons`.

## Phạm vi lượt này

- Đã sửa BE local và thêm HTTP test cho fallback cùng ưu tiên catalog riêng.
- Đã thêm catalog demo vào `RoadGuardSystem.API/appsettings.json` cho source local.
- Chưa cập nhật Ubuntu hoặc Web.
- Hai test HTTP cô lập cho fallback và ưu tiên catalog riêng đã đạt 2/2. Chưa chạy full N01–N12 hoặc kiểm MinIO vì thay đổi này chỉ đọc cấu hình catalog.
