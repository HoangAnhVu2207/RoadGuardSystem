# PM29 · Tích hợp Web PM và Giám sát

Dùng [OpenAPI bổ sung PM29](openapi.pm29.json) trên nền PM13. Đối chiếu thời điểm mở lại và SHA trong News trước khi bật chức năng trên QA. Các ví dụ trích trường liên quan. UUID là khóa thao tác, mã 5 ký tự để hiển thị. Dùng cookie Web và CSRF cho lệnh ghi như PM13.

| Phiếu | Chỗ tích hợp | Hướng dẫn |
|---|---|---|
| L01 | Tổng quan PM/SUP | Kiểm tra bên dưới |
| C01, C02, M01, M02 | Điều phối, lịch sử bề rộng, mật độ và bản đồ nhiều dự án | [Bản đồ](maps.md) |
| C03, C04 | Lịch, ưu tiên, hàng chờ gói SUP, tab sẵn sàng PM | [Vận hành](operations.md) và [Case](maps.md) |
| C05 | Ảnh trên thẻ | [Ảnh Crew](operations.md) và [ảnh Reporter](maps.md) |
| C06 | Sắp xếp phía server | Ba tài liệu chuyên mục và bảng dưới |
| C07 | Nhiệm vụ, kết quả, gói và đọc lại sau W31 | [Vận hành](operations.md) |
| C08–C10 | Nhật ký, thông báo, chuyến bay và AI | [Tra cứu](communications.md) |

## L01 · Tổng quan

BE xử lý danh sách clip đã đạt hoặc bằng chứng phủ dải còn thiếu như mảng rỗng khi tính tiến độ. Chuyến chưa đủ bằng chứng không được tính hoàn thành. Không đổi hợp đồng. Dùng GET /api/v1/projects/operations/summary để đọc tổng, thêm ?projectIds={UUID} để giới hạn theo dự án. Ví dụ rút gọn cho PM với một dự án trống

```json
{"totals":{"projects":1,"routes":0,"openCrewTasks":0,"openDefects":0,"openPackages":0,"pm":{"pendingResults":0}}}
```

Kiểm tra PM và SUP riêng. Duyệt hết trang GET /api/v1/projects, so từng dự án với projects[] của lần đọc tổng khi dữ liệu đứng yên. SUP dùng totals.supervisor. Khi lỗi mạng hoặc 500 giữ trạng thái chưa biết và ghi correlationId. Không thay bằng số 0. Thử chuyến vừa nhận, chưa có clip, thiếu bằng chứng, đủ và thay clip.

## C06 · Danh bạ và danh sách phụ

P là /api/v1/projects/{projectId}. Mọi dòng dưới dùng GET. Giữ nguyên quyền và mặc định khi bỏ sort. Ví dụ P/exports?sort=newest&limit=2. Trang trống trả `{"items":[],"nextCursor":null}`. Với trang có dữ liệu, truyền nguyên nextCursor đã mã hóa URL vào cursor. Đổi dự án, bộ lọc hoặc thứ tự thì bỏ cursor. Nếu một dòng vừa bị thay đổi, đọc lại từ trang đầu. Không dùng UUID làm mã nghiệp vụ.

| Đường dẫn | Tham số | Cách đọc |
|---|---|---|
| P/members | sort=name | Tên hiển thị tiếng Việt tăng dần rồi membershipId. Bỏ sort để giữ thứ tự ID. |
| P/operations/members | Không cần sort | Đã xếp tên tiếng Việt rồi membershipId, chỉ đọc người đủ phạm vi điều phối. |
| P/offline/packages | sort=newest hoặc oldest | Mốc đăng ký gói tại server. DTO tóm tắt không có mốc này, không suy từ giờ thiết bị. |
| P/exports | sort=newest hoặc oldest | createdAt của lần xuất do người đang đăng nhập yêu cầu. |
| P/retention/evaluations | sort=newest hoặc oldest | createdAt, chưa có mã đánh giá riêng. |
| P/validation-runs | runSort=datasetAsc hoặc datasetDesc, pairSort=sampleAsc hoặc sampleDesc | Đổi runSort chỉ đặt lại runOffset=0. Đổi pairSort chỉ đặt lại pairOffset=0. |

Ví dụ P/validation-runs?runSort=datasetDesc&pairSort=sampleAsc&runOffset=0&pairOffset=2&limit=2. Đọc runs, pairs, nextRunOffset, nextPairOffset độc lập. Cùng thời gian hoặc tên thì UUID tăng. Cặp so theo sampleId rồi groundTruthId và derivedMeasurementId. Kiểm tra hai trang, đổi sort giữa chừng và kiểm tra 400 với sort không hợp lệ, 403 ngoài quyền. Không cộng tổng từ trang hiện tại.

## Giới hạn

Chưa định nghĩa tỷ lệ duyệt SUP, hạn bảo hành đại diện toàn dự án hoặc tiêu chí đúng/sai AI. Giữ ẩn các chỉ số này. Mốc tên Crew, nguồn ảnh, thời gian biên nhận và độ đầy đủ nhật ký có giới hạn nêu trong từng tài liệu. Không thay đổi luồng ký offline, nhận việc hay nghiệm thu.
