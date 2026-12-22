# RoadGuard Web | Xem nhanh ảnh Reporter, FIELD, Fast Track và NORMAL

**Phạm vi:** PM/Supervisor trên Web hiện có. Bản BE local dựa trên develop d29b4370. Chưa cập nhật Ubuntu. Chỉ bật tích hợp ở môi trường có bản BE hỗ trợ. Không sửa Mobile hoặc quy trình upload, VERIFIED, đồng bộ offline và nghiệm thu.

## 1. Thay đổi nhỏ nhất phía Web

Giữ nguyên hàm tải bản gốc. Thêm hàm lấy ảnh xem nhanh bằng chính URL content được BE cấp hoặc service hiện có đã kiểm tra. Thêm query **imagePreview=640**. Trả về một Blob WebP, cạnh dài tối đa 640 px, giữ tỷ lệ, không phóng to ảnh nhỏ. Không thay tên file, ID, đường dẫn, host, quyền hay checksum trong hồ sơ.

| Hành động | Dùng gì |
|---|---|
| Danh sách, thẻ, thanh ảnh, hộp xem nhanh | Tải preview khi ảnh sắp vào viewport. |
| Bấm phóng to, đối chiếu chi tiết, xác định vết nứt hoặc số đo, tải về | Gọi hàm ảnh gốc. Duy trì kiểm tra version, kích thước, checksum, MIME và quyền như hiện tại. |
| Ảnh nhỏ đã biết kích thước ≤128 KiB | Có thể gọi thẳng luồng gốc nếu rẻ hơn, không gọi cả hai. Không gọi thêm metadata chỉ để quyết định ngưỡng này. |
| Xác minh, liên kết Report, tái sử dụng chứng cứ, ký, nghiệm thu, PDF | Dùng reference và version gốc. Không upload WebP trở lại hoặc lấy ETag preview làm If-Match cho thao tác nghiệp vụ. |

Đây là thay đổi opt-in. Client không gửi query vẫn nhận bản gốc. Không gửi tham số lên URL presigned. Không thay preview ảnh bằng preview video. Không sử dụng thumbnail AI cho ảnh Mobile.

## 2. Năm đường GET được hỗ trợ

Prefix `/api/v1`. `P` = `projects/{projectId}`. `I` = `P/repair-packages/{packageId}/items/{itemId}`. Các ký hiệu chỉ để rút gọn bảng.

| Ngữ cảnh | Đường dẫn sau prefix | sourceVersion tùy chọn |
|---|---|---|
| Phản ánh gốc và ảnh bổ sung trong Case | `cases/{caseId}/reports/{reportId}/evidence/{evidenceId}/content` | `fileVersion` từ evidence |
| Nhiệm vụ đo FIELD, ảnh trước/sau, evidence reuse đủ quyền | `P/field-inspection-tasks/{taskId}/evidence/{fileId}/content` | Checksum SHA-256 gốc đúng chuỗi BE trả |
| Nguồn trong gói sửa chữa | `I/source-evidence/{evidenceId}/content` | Checksum nếu có. Nếu chỉ có contentPath thì bỏ pin. |
| Nhiệm vụ nguồn trong gói sửa | `I/source-tasks/{taskId}/evidence/{fileId}/content` | Checksum gốc |
| File ảnh FIELD/điểm R2 được cho phép trên route file chung | `files/{fileId}/content` | `version` của **file**, không dùng checksum hoặc version của task |

- Dùng đúng URL và reference của màn hiện tại. Đặc biệt contentPath của Case sử dụng **evidenceId**, khác fileId. Không tự đổi sang route file chung khi đường theo ngữ cảnh trả 403/404.
- Endpoint file chung cho preview chấp nhận BEFORE, AFTER, MEASUREMENT, FIELD_OBSERVATION_BEFORE, FIELD_POINT_MEASUREMENT, FIELD_POINT_AFTER và vẫn yêu cầu quyền đọc file. Điều này không mở quyền mới cho bất kỳ vai trò nào.
- Luồng riêng của Reporter, publication, AI và video giữ nguyên API chuyên biệt. Với ảnh AI đã có thumbnail riêng, tiếp tục dùng contract AI. Không gắn query mới hàng loạt lên mọi file.
- `sourceVersion` chỉ có ý nghĩa cùng `imagePreview=640`. Gửi chuỗi đúng như metadata gốc, không thêm dấu nháy ETag, không đổi chữ hoa/thường. Dùng params của HTTP client để mã hóa dấu +, / và =. Không có pin thì bỏ hẳn trường. Không dùng ID rút gọn.

Ví dụ cho hồ sơ có nhiều ảnh:

```http
GET /api/v1/cases/{caseId}/reports/{reportId}/evidence/{evidenceId}/content?imagePreview=640&sourceVersion=AAAAAAAAB%2B8%3D
GET /api/v1/projects/{projectId}/field-inspection-tasks/{taskId}/evidence/{fileId}/content?imagePreview=640
GET /api/v1/files/{fileId}/content?imagePreview=640
```

## 3. Tích hợp vào Web cũ

Đường dẫn tham khảo theo checkout local khoa025ne/FE_Drone_Web. Kiểm tra lại tên component nếu nhánh Web đã thay đổi.

1. `src/api/services/caseReportService.ts` — giữ contentUrl kiểm origin, path và bộ ba ID. Thêm imagePreview bên cạnh image. Hàm image hiện chỉ nhận JPEG/PNG và so sánh ETag gốc nên cần tách hàm. Dùng ở caseReportQueries, đối chiếu nguồn, PM/SUP mở Report gốc và bổ sung. Không thay API liên kết phản ánh trùng.
2. `fieldTaskReadService.ts` — thêm nhánh preview theo đúng sourceTaskPath hiện tại. Nếu có checksum đã ghim, gửi pin ngay trong GET preview. Giữ bước metadata và đối chiếu kích thước gốc trong evidenceImage khi mở ảnh gốc.
3. `FieldSubmissionBlock.tsx`, `ReuseSavedResult.tsx`, `acceptanceService.ts`, `repairLateClaimService.ts` — dùng chung loader preview cho ảnh nhỏ. Không lấy preview làm bằng chứng nộp lại. Với gói được chuyển giao, giữ nguyên project/package/item/task của contentPath đang được phép.
4. `fieldObservationService.ts` — cho PM/SUP xem ảnh phát hiện và điểm R2 qua route file khi có quyền. Nếu trạng thái chưa được phép xem thì hiển thị đúng trạng thái, không thử tài khoản hoặc đường dẫn thay thế.
5. Rà danh sách nhóm lỗi, lô đo, lô NORMAL, hậu kiểm Fast Track, nghiệm thu. Chỉ thay nơi thực sự gọi 5 đường trên. Không thiết kế lại trang. Nếu màn chậm trước khi có request ảnh, đo riêng phần lấy metadata và enrichReporterInfo.

### Mẫu TypeScript cho loader dùng chung

```ts
// url phải do service hiện có kiểm tra và thuộc API tin cậy.
// Giữ cơ chế cookie / refresh / authEpoch của app.
async function getEvidencePreview(url: string, sourceVersion: string | undefined, signal: AbortSignal) {
  const epoch = useAuthStore.getState().authEpoch
  const res = await apiClient.get<Blob>(url, {
    params: { imagePreview: '640', ...(sourceVersion ? { sourceVersion } : {}) },
    responseType: 'blob',
    signal,
  })
  if (signal.aborted || epoch !== useAuthStore.getState().authEpoch)
    throw new DOMException('Phiên đã thay đổi', 'AbortError')
  if (res.data.type.split(';')[0] !== 'image/webp' || !res.data.size)
    throw new Error('Chưa nhận được bản xem nhanh hợp lệ')
  return res.data
}
```

Hàm chỉ minh họa phần thành công. Với Axios, khi Content-Type là application/problem+json, đọc error.response.data.text() nếu là Blob, parse JSON và giữ status, code, correlationId như service hiện hành. Không giao token cho URL ngoài origin đã kiểm tra.

### Tránh tải trùng và lộ ảnh giữa các phiên

- Tách cache key preview và original. Bao gồm authEpoch, actor, project, đường theo ngữ cảnh, pin nguồn và profile. Không dùng fileId đơn lẻ. Chỉ gộp request đang chạy đúng khóa. Không lưu ảnh vào localStorage, service worker hay cache dùng chung.
- Giới hạn 3–4 lượt đang tải. Ưu tiên ảnh đầu, dùng IntersectionObserver hoặc lazy loading hiện có. Khi mở trang, không tải ngay mọi ảnh ẩn của mọi dòng.
- Tạo Object URL từ Blob khi mount. Hủy request và revokeObjectURL khi đổi resource, ngắt phiên hoặc unmount. Bỏ response đến muộn. Xóa ảnh đang hiển thị nếu quyền hoặc liên kết thay đổi. Mở lại sau khi chuyển hồ sơ phải kiểm quyền mới.
- Server gửi private, no-store. RAM phía BE chỉ giữ byte dẫn xuất tạm thời. Web cần đọc lại theo quyền hiện tại. Không dùng ETag WebP để xác minh ảnh gốc, không dựa vào 304.

## 4. Phản hồi và thao tác

| HTTP / code | Xử lý Web |
|---|---|
| 200 image/webp | Hiện preview. Content-Length và ETag thuộc bản xem nhanh. |
| 200 JPEG/PNG khi đã yêu cầu preview | Có thể đang ở BE cũ bỏ qua query. Không gọi tự động lần hai. Tắt tích hợp trên môi trường chưa cập nhật. |
| 400 invalid_image_preview | Sửa tham số, chỉ dùng 640. Không retry. |
| 401 | Dùng luồng phiên hiện hành. Không lặp request vô hạn. |
| 403 / 404 | Xóa ảnh cũ, giữ thông báo quyền/không còn nguồn theo contract. Không fallback sang đường gốc. |
| 409 / 412 | Làm mới trạng thái và reference đúng ngữ cảnh, kiểm version mới. Không tự bỏ pin để thử lại. |
| 503 preview_unavailable | Hiện ô chờ và nút thử lại. Tôn trọng Retry-After nếu có. Thử tự động tối đa một lần nếu ảnh còn hiển thị. Cho phép người dùng chủ động mở bản gốc theo quyền nếu thực sự cần. |
| Timeout, 429, 5xx | Không nhận định ảnh mất hoặc chưa VERIFIED. Báo lỗi tải, giới hạn retry, giữ thông tin chẩn đoán đã lọc. |

## 5. Nghiệm thu cùng BE

- Xác minh OpenAPI của môi trường có imagePreview và sourceVersion cho đúng GET trước khi bật. Chọn một ảnh đã được phép đọc, kiểm Network có WebP và không có request tải gốc song song.
- Kiểm PM/SUP, ảnh gốc và bổ sung, task Crew, ảnh đã tái sử dụng, gói chuyển giao, điểm R2, nhãn không đủ quyền, thay đổi liên kết và logout.
- Mở 1, 6, 20 ảnh. Đo từ lúc bấm mở đến ảnh đầu hiện thật, thời gian sáu ảnh, tổng byte, lượt trùng và lỗi. Tách cache nóng/lạnh, mạng thường và mạng giới hạn. Khi phóng to, kiểm JPEG/PNG gốc đúng checksum/version.
- Đảo thứ tự phản hồi giữa hai dự án, offline rồi online, thu hồi quyền khi đang xem, pin cũ và quá tải 503. Không hiển thị ảnh người trước.
- Khi báo chậm, gửi tên màn, thời điểm + múi giờ, role, kích thước, HTTP status, correlationId, timing DNS/TLS/TTFB/download/render và loại mạng. Không gửi ảnh riêng tư, cookie, bearer, GPS hay URL ký.
- Nếu timeout ngay trước TLS, tách sự cố kết nối Funnel khỏi tốc độ encoder. Khi cần rollback, tắt query trên Web và dùng lại hàm gốc. Cờ BE Features:EvidenceImagePreviewEnabled=false chỉ dừng phục vụ preview và trả 503 cho yêu cầu hợp lệ, không tự đổi response sang file gốc.

## 6. Số đo BE local và thứ tự bật trên Web

Đo qua HTTP TestServer với SQL Server và MinIO cô lập. Sáu file JPEG 3072 × 2304 có ID riêng, cùng mẫu hình tổng hợp. Tổng dung lượng giảm từ 32.465.976 byte xuống 277.200 byte (giảm 99,15%). Mỗi lượt vẫn có sáu GET ảnh.

| Lượt đo | Sáu ảnh gốc | Preview lạnh | Preview nóng P50 | Preview nóng P95 |
|---|---:|---:|---:|---:|
| Regression | 251 ms | 1.168 ms | 123 ms | 144 ms |
| Kiểm lại Case | 782 ms | 1.644 ms | 146 ms | 1.277 ms |

Mỗi lượt đo nóng gồm 30 lần lấy bộ sáu ảnh. Lần đầu tạo preview chậm hơn tải gốc trên mạng local. P95 dao động nhiều giữa hai lượt. Chưa đo thời gian hiển thị trình duyệt hoặc tốc độ qua Funnel.

Bật thử lần lượt Case → FIELD → Repair/R2 khi đã xác nhận đúng bản BE. Trên mạng 10 Mbit/s, RTT 100 ms, mục tiêu khi cache nóng là P95 ảnh đầu hiện trong 1,5 giây và sáu ảnh trong 4 giây. Khi cache lạnh, mục tiêu ảnh đầu trong 3 giây. Đo thêm ảnh nhỏ 75 KiB và kiểm thời gian upload. Dừng bật nếu phát hiện sai quyền, ảnh gốc khác, lỗi 5xx tăng hoặc tải chậm hơn.
