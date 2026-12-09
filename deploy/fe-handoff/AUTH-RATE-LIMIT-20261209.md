# Bàn giao FE · Giới hạn đăng nhập và OTP

Ngày 09/12/2026. Gói đã qua 1.903 bài kiểm thử API trên local, gồm multipart với MinIO. Tại thời điểm bàn giao, Ubuntu đang chạy `b8bb9d31`. Dùng mock `429` để tích hợp giao diện trong lúc chờ bản phát hành. [Health API](https://roadguardsystem.tail79aea8.ts.net/health)

## API và màn hình cần cập nhật

Tất cả các dòng bên dưới dùng phương thức `POST`. Tiếp tục dùng payload hiện có. Web dùng WebSession với cookie và CSRF. Android dùng route và token hiện tại.

| API | Mục đích |
| --- | --- |
| `/api/v1/auth/web/login` | Đăng nhập Web và tạo WebSession |
| `/api/v1/auth/android/login` | Đăng nhập ứng dụng Android |
| `/api/v1/auth/login` | Đăng nhập cho client bearer dùng route này |
| `/api/v1/auth/reporter-registrations` | Bắt đầu đăng ký Reporter và gửi mã OTP |
| `/api/v1/auth/reporter-registrations/resend` | Gửi lại OTP đăng ký |
| `/api/v1/auth/reporter-registrations/verify` | Xác nhận OTP đăng ký |
| `/api/v1/auth/reporter/password-reset/request` | Yêu cầu OTP đặt lại mật khẩu Reporter |
| `/api/v1/auth/reporter/password-reset/confirm` | Xác nhận OTP và đặt mật khẩu mới |
| `/api/v1/auth/password-recovery-requests` | Gửi yêu cầu hỗ trợ khôi phục mật khẩu |

## Xử lý trên Web và Android

1. Khi nhận HTTP `429` và `code: "rate_limited"`, lấy số giây dương từ `retryAfterSeconds`. Có thể đọc `Retry-After` nếu body thiếu giá trị hợp lệ. API cho phép JavaScript đọc header này ở các Web Origin đã được cấp quyền.
2. Hiển thị “Thử lại sau N giây” cạnh nút của thao tác vừa bị giới hạn. Giữ dữ liệu form trong phiên hiện tại và tạm khóa nút đó.
3. Bật lại nút khi hết giờ. Chỉ gửi lại khi người dùng bấm. Nếu server trả `429` lần nữa, lấy thời gian chờ mới từ phản hồi đó.
4. Các lỗi sai mật khẩu, OTP sai, OTP hết hạn, hết lượt hoặc cooldown OTP hiện có tiếp tục xử lý theo mã lỗi tương ứng. Hết thời gian của `rate_limited` chỉ cho phép thử lại thao tác. Khi cần tra lỗi, gửi `correlationId` và thời điểm xảy ra.

Upload, chạy lại AI, export, renew, kiểm tra CSRF và logout nằm ngoài giới hạn mới.

## Checklist FE

- Web và Android đều hiển thị đếm ngược từ 12 giây khi mock `429 rate_limited` trả `retryAfterSeconds: 12`. Nút mở lại đúng lúc và trình duyệt hoặc ứng dụng chỉ gửi một request khi người dùng bấm lại.
- Luồng đăng ký và đặt lại mật khẩu hiển thị thời gian chờ ở đúng nút gửi, gửi lại hoặc xác nhận. Mã OTP hết hạn vẫn đưa người dùng về bước phù hợp.
- Sau khi server chạy SHA mới, kiểm đăng nhập, CORS đọc `Retry-After` từ Web Origin của đội và thao tác nghiệp vụ trong phiên đã đăng nhập. Theo dõi Network để xác nhận upload, chạy lại AI và export vẫn dùng API hiện hành.
