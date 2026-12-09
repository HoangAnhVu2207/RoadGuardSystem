# Audit validation và tính đầy đủ của luồng API RoadGuard

**Status: PROPOSED — bản spec để owner chốt, chưa triển khai audit hoặc sửa code.** Yêu cầu ngày 09/12/2026: làm rõ phạm vi kiểm tra mọi API, dữ liệu thiếu/sai và lỗi phát sinh ở bước sau do bước trước nhận thiếu dữ liệu.

Bổ sung theo quyết định mới nhất của owner cùng ngày: rate limit chỉ áp dụng cho đăng nhập và OTP/email phục vụ xác thực; FE hiển thị thời gian chờ để thử lại đúng thao tác. Upload, chạy lại AI, export và các API nghiệp vụ khác không thuộc limiter mới. Phạm vi, yêu cầu đếm ngược và ba nhóm ngưỡng tại mục 6.2 là `TARGET_CONFIRMED` sau xác nhận “Tôi đồng ý” của owner. Contract mới bên dưới vẫn là `PROPOSED`; xác nhận spec không phải bằng chứng limiter hoặc countdown đã có hiệu lực trên server/FE.

Người soạn: Anh/Codex. Nhánh quan sát: `codex/anh-drone-gps-validation`. Base/HEAD và `origin/develop` sau fetch: `a978b9c0b8b565c77e653339c2902d3f8a470ea0`. Working tree sạch trước khi soạn. `origin/deploy`: `b8bb9d3117084d92e231eafab9ddf8ec35128c97`; đây là đối chiếu Git, không phải kiểm runtime mới trong lượt này. Thay đổi được thực hiện trong lượt này chỉ gồm file spec này.

## 1. Mục tiêu và cách hiểu “mọi API đã bắt lỗi”

Mục tiêu là tìm và khép các khoảng trống khiến dữ liệu thiếu/sai được sử dụng để chuyển bước nghiệp vụ, ghi dữ liệu không hợp lệ hoặc làm luồng bị kẹt. Không yêu cầu mọi trường đều bắt buộc ngay khi tạo hồ sơ.

Chỉ được kết luận **“đã kiểm đủ theo danh mục và quy tắc của SHA đã chốt”** khi:

1. Kiểm kê đủ các operation thực sự được ứng dụng đăng ký, kèm version, alias và điều kiện cấu hình.
2. Mỗi operation có quy tắc theo từng trường, quyền, trạng thái và quan hệ dữ liệu; phân biệt bắt buộc, tùy chọn và bắt buộc có điều kiện.
3. Mỗi quy tắc áp dụng có bằng chứng kiểm thử tương ứng, gồm ca hợp lệ và ca vi phạm. Với thao tác ghi, kiểm cả trạng thái bền vững và tác động phụ.
4. Mỗi nhánh thiếu dữ liệu/lỗi có kết quả xác định và đường xử lý tiếp, hoặc trạng thái kết thúc có lý do; không im lặng bỏ qua hay báo hoàn tất giả.

Không tuyên bố “mọi payload sai có thể tồn tại đều đã được thử”. Phạm vi chứng minh là danh mục operation, ma trận quy tắc và các nhóm ca kiểm được công bố tại một SHA cố định. Endpoint mới hoặc quy tắc đổi làm mất hiệu lực phần bằng chứng liên quan cho đến khi kiểm lại.

## 2. Căn cứ và giới hạn đã xác minh

| Nhãn | Căn cứ | Ý nghĩa |
| --- | --- | --- |
| `TARGET_CONFIRMED` | Yêu cầu owner trong chat | Cần kiểm toàn dự án, đặc biệt trường hợp nhận thiếu thông tin rồi lỗi ở bước sau. Lượt này làm rõ spec. |
| `CURRENT_VERIFIED` | [Cấu hình lỗi và model binding](../../RoadGuardSystem.API/Extensions/ServiceCollectionExtensions.cs), `AddProblemDetails`, `InvalidModelStateResponseFactory` | Đã có cơ chế lỗi chung, correlation ID và lỗi binding. Không chứng minh đủ validation nghiệp vụ. |
| `CURRENT_VERIFIED` | [Manual Swagger contracts](../../RoadGuardSystem.API/Extensions/ManualSwaggerContracts.json), [source expectations](../../tests/RoadGuardSystem.ApiTests/Contracts/swagger-source-expectations.json), [ManualSwaggerContractTests](../../tests/RoadGuardSystem.ApiTests/Authentication/ManualSwaggerContractTests.cs), `ProductionInventoryAndEvidenceExcerptsMatchCurrentSource` | Hai danh mục có 238 mục. Test đối chiếu các operation có `x-roadguard-api-id` và trích đoạn source; chưa chứng minh mọi route hoặc mọi payload được kiểm. |
| `CURRENT_VERIFIED` | [Gói validation đã phát hành](BE-VALIDATION-VALI-20261209.md) | Reason 1.000 ký tự, upload sai role, Field Discovery, Notifications và time-anchor âm đã có bằng chứng riêng. Giữ làm hồi quy, không coi là audit toàn bộ. |
| `CURRENT_VERIFIED` | [IdentityOnboardingOptions](../../RoadGuardSystem.Services/Options/IdentityOnboardingOptions.cs), [IdentityOnboardingRepository](../../RoadGuardSystem.Repositories/Implementations/Identity/IdentityOnboardingRepository.cs), [ReporterPasswordResetService](../../RoadGuardSystem.Services/Implementations/Authentication/ReporterPasswordResetService.cs) | Mặc định source: OTP sống 10 phút, tối đa 5 lần thử, cooldown gửi lại 60 giây, tối đa 3 lần gửi lại/15 phút; reset dùng tối đa 4 lần gửi/15 phút. Không đồng nghĩa runtime dùng đúng mặc định. Chưa thấy đăng ký `AddRateLimiter`/`UseRateLimiter` trong source API đã rà. |
| `TARGET_CONFIRMED` | [Spec GPS, bay bổ sung và dữ liệu bắt buộc](DRONE-GPS-SUPPLEMENT-AND-VALIDATIONS.md) | Giữ các quy tắc đã chốt; không dùng lại đề xuất cũ cho phép clip hở GPS vào AI. |
| `UNKNOWN` | Tổng operation thực tế và tổng quy tắc cần kiểm tại base này | Chỉ chốt sau khi khám phá routing và đối chiếu đầy đủ. Các số endpoint trong tài liệu cũ là mốc lịch sử. |

Nguồn nghiệp vụ gồm [quyết định đã xác nhận](../../docs/product/confirmed-decisions.md) và spec được owner giao có liên quan. [Bản đồ module](../../.agents/modules/README.md) dùng để tìm nguồn, không lấy các nhận định lịch sử trong đó làm hiện trạng. Code xác nhận cách đang hoạt động; khi thiếu căn cứ nghiệp vụ thì ghi `UNKNOWN` hoặc `PROPOSED`, không tự chốt quy tắc từ code hay test.

## 3. Phạm vi kiểm kê

Bao gồm API BE đang đăng ký ở cấu hình phát hành được hỗ trợ: GET và các thao tác ghi, WebSession/CSRF, bearer, route public, route nội bộ, legacy/alias còn hoạt động và route vận hành. Route chỉ dành cho test được tách rõ và không tính vào mẫu số production. Route có điều kiện cấu hình được ghi profile và kiểm tại profile đó trên local cách ly; không bật tính năng trên server để lấy số đếm.

Lấy danh mục từ routing thực tế (`EndpointDataSource`), đối chiếu API Explorer/action descriptors, controller và các `Map*` ngoài controller trong [Program.cs](../../RoadGuardSystem.API/Program.cs). Swagger là một nguồn đối chiếu. Không dùng riêng số dòng attribute HTTP hoặc 238 mục manual làm tổng API.

Đơn vị kiểm kê là **HTTP method + route template + API version + profile cấu hình**. Giữ thông tin alias/action dùng chung. Rule dùng chung có thể tái sử dụng test theo nhóm tương đương nhưng từng operation vẫn phải được ánh xạ; quyền, binding và projection đặc thù của route phải có bằng chứng riêng. Method do framework sinh như HEAD/OPTIONS ghi rõ cách xử lý và căn cứ kiểm, không tự bỏ qua.

Các nhóm phải được đối chiếu với danh mục mới:

| Nhóm | Nội dung trọng tâm |
| --- | --- |
| Identity, Reporter, staff | Đăng nhập/cookie/CSRF, OTP/đặt lại mật khẩu, lời mời, role, thành viên và quyền đọc. Không tự đổi chính sách giữ/xóa OTP. |
| Dự án, GIS, tuyến, bảo hành | Ngày bắt buộc, cửa sổ bảo hành, geometry/CRS, segment, lịch và version từng lượt. |
| Survey, dataset, upload, AI | File đúng chủ thể/mục đích/dự án, multipart/complete/VERIFIED, SRT/GPS, preview, job/attempt/result, retry và bổ sung. |
| Report, Case, candidate, Defect | Nguồn liên kết thực tế, quyết định theo nguồn, scope, ảnh minh chứng, trạng thái và GPS đúng loại. |
| Đo đạc, Field Discovery, Normal/Fast Track | Assignment, ảnh/số đo, hạn, điều kiện duyệt/bắt đầu/kết thúc, an toàn, grant và lỗi mới hiện trường. |
| Offline, repair completion, bàn giao | Actor gốc, chứng cứ, time-anchor, replay, concurrency, nộp muộn và điều kiện đóng. |
| Notifications, báo cáo và các route còn lại | Metadata/nullability, ownership, export, quản trị danh mục, nhãn huấn luyện, retention và route vận hành. |

Kiểm contract BE–AI và worker do BE gọi để xác minh dữ liệu được nhận, retry và đọc kết quả. Chất lượng model, tốc độ inference, tối ưu codec và audit toàn bộ source FE/APK nằm ngoài gói. Phát hiện liên quan GPS điều hướng do Huy phụ trách phải bàn giao đúng writer, không sửa trùng.

## 4. Phân loại trường và điểm chặn

Với từng trường/điều kiện, ghi rõ: loại dữ liệu, miền giá trị, đơn vị, độ chính xác, chuẩn hóa, quan hệ với trường khác, căn cứ và **bước bắt đầu bắt buộc**.

| Loại | Hành vi cần chứng minh |
| --- | --- |
| Bắt buộc khi nhận yêu cầu | Thiếu/sai bị chặn trước khi ghi nghiệp vụ phụ thuộc. Không thay bằng giá trị mặc định thiếu căn cứ. |
| Tùy chọn | Bỏ trường hoặc `null` được xử lý đúng contract; không tự tạo GPS, minh chứng hoặc ngày thay thế. |
| Bắt buộc ở bước chuyển trạng thái | Được lưu nháp/hồ sơ chưa đủ nếu nghiệp vụ cho phép; không được duyệt, giao việc hoặc đóng khi chưa đủ điều kiện của bước đó. |
| Kết quả xác minh nền | Được nhận upload/dataset theo contract; trạng thái nền phân biệt đang kiểm, lỗi nguồn và lỗi hệ thống. Chưa đạt thì không tạo công việc downstream cần điều kiện đó. |

Các quy tắc đã chốt cần giữ nguyên khi audit:

- Upload và nộp dataset hợp lệ vẫn có thể thành công trước khi kiểm SRT. Clip thiếu SRT GPS hợp lệ hoặc có đoạn hở GPS không được đưa vào AI. Clip đạt trong cùng dataset vẫn được xét riêng. Lỗi storage/FFmpeg/truyền SRT không tự biến thành yêu cầu Operator bay lại; dùng nhánh lỗi hệ thống và retry giới hạn.
- PM yêu cầu bay bổ sung bằng luồng hiện có đến khi có dữ liệu đạt đúng nhánh/phạm vi. Dataset lỗi không được dùng để lách điều kiện baseline/đóng phạm vi. Không hủy hiệu lực quyết định lịch sử đã lưu.
- Crew được nộp Field Discovery thiếu ảnh/GPS/số đo để về `PENDING_PM`. PM `KEEP_NEW` phải có ảnh `BEFORE` hợp lệ đã `VERIFIED` theo spec; Fast Track vẫn cần toàn bộ điều kiện riêng. Không thêm yêu cầu GPS bắt buộc cho mọi báo cáo Crew.
- Ngày hết bảo hành bắt buộc khi tạo dự án; hạn mới khi giao Crew phải ở tương lai. Giữ các ngoại lệ đã chốt cho đổi Crew với hạn cũ, đồng bộ offline và replay thành công.
- Reason tối đa 1.000 ký tự sau trim; time-anchor mới từ chối giá trị âm nhưng cho phép 0/null theo contract hiện hành.

Đây là ví dụ quan trọng: “API nhận hồ sơ thiếu thông tin” chỉ là lỗi khi thông tin đó bắt buộc **ở bước đang thực hiện**, hoặc việc nhận cho phép bước sau vượt điều kiện. Không chặn mọi hồ sơ chưa đủ bằng một validator chung.

## 5. Ma trận kiểm bắt buộc

Mỗi operation được rà các nhóm dưới đây. Nhóm không áp dụng phải có lý do, không để ô trống.

| Nhóm | Ca cần xét theo contract từng API |
| --- | --- |
| Binding và định dạng | Không body, JSON hỏng, `null`, sai kiểu, GUID rỗng/sai, timestamp/offset sai, enum ngoài miền, content type không hỗ trợ. |
| Chuỗi và số | Rỗng/khoảng trắng, trim, min/max và ngay ngoài cận, Unicode, âm/0, overflow, precision, đơn vị và dimension. Giới hạn tính ký tự/byte phải theo contract thực tế. |
| Collection và tham chiếu | Rỗng, item null/trùng, quá số phần tử, ID không tồn tại, sai dự án/chủ sở hữu/mục đích, nguồn không thực sự liên kết. |
| Thời gian, GPS, hình học | Thứ tự ngày, UTC/múi giờ, thời điểm tiếp nhận, khoảng GPS/timeline, tọa độ ngoài miền, CRS/geometry. Không lấy tọa độ drone hoặc ảnh thay cho vị trí Defect. |
| Quyền và transport | Anonymous, role sai, actor sai, khác dự án, assignment đã hết hiệu lực; WebSession thiếu/sai CSRF và bearer theo route được hỗ trợ. Kiểm quyền đọc file và metadata. |
| Trạng thái và đồng thời | Sai bước, đã đóng/hủy, ETag/If-Match thiếu hoặc cũ, hai yêu cầu tranh chấp, khóa idempotency lặp với payload giống/khác. |
| File và xử lý nền | File chưa VERIFIED, không đúng nguồn, size/checksum/parts/ETag sai, SRT lỗi, sidecar sai clip, worker thất bại, restart/retry/callback lặp hoặc đến muộn. Không giả định mọi API có cùng bộ kiểm file. |
| Đọc và projection | GET trả đủ version/ETag, nullability/metadata, nguồn và minh chứng đúng scope. Không rò dữ liệu hoặc báo trạng thái thành công khi dữ liệu chưa đạt. Phân biệt chưa có dữ liệu với lỗi API. |
| Chống spam xác thực | Chỉ các route đăng nhập/OTP/email xác thực trong allowlist: khóa đếm, cửa sổ/burst, 429, thời gian chờ và chống lách qua alias/session. Các route khác ghi không áp dụng limiter mới và kiểm không bị ảnh hưởng. |

Ưu tiên ca vi phạm từng điều kiện trên một fixture hợp lệ. Sau đó chọn ca kết hợp dựa trên rủi ro để kiểm thứ tự guard và nguy cơ lách điều kiện. Unknown JSON fields, alias cũ, enum dạng số, chuẩn hóa và default là các điểm tương thích cần đối chiếu; không đổi toàn dự án sang chế độ parser nghiêm ngặt chỉ để test xanh.

### Chuẩn kết quả HTTP

- Status, mã lỗi, trường lỗi, body và header phải khớp contract đã chốt của operation. Không đồng loạt đổi mọi lỗi sang `400`.
- Phân biệt binding/validation, chưa xác thực, cấm quyền, không tìm thấy hoặc che tồn tại tài nguyên, conflict nghiệp vụ, version cũ và lỗi phụ thuộc. Mã `400/401/403/404/409/412/422/413/415/429` chỉ áp dụng khi có căn cứ cho route đó.
- Theo cơ chế lỗi hiện hành, đối chiếu `code`, `correlationId` và đường dẫn trường khi được contract quy định. Không lộ stack trace, đường dẫn máy, secret, OTP hay URL có chữ ký trong lỗi/log bàn giao.
- Payload vi phạm quy tắc đã chốt không được gây lỗi 500 không xử lý. Exception handler đổi exception thành ProblemDetails không được tính là đã có validation đúng.
- Route constraint có thể trả 404 cho ID sai định dạng; ghi đúng căn cứ thay vì tự yêu cầu 400. Ca kiểm precedence nhiều lỗi không thay thế ca kiểm từng guard.

## 6. Giới hạn đăng nhập, OTP/email xác thực và hiển thị thời gian chờ

### 6.1. Mục tiêu, phạm vi và hiện trạng

`TARGET_CONFIRMED`: chỉ giảm spam ở đăng nhập, yêu cầu/gửi lại email OTP phục vụ xác thực và xác nhận OTP/khôi phục mật khẩu. Khi bị giới hạn tạm thời, hiển thị số giây còn phải chờ để thử lại đúng thao tác. Không mở rộng sang email nghiệp vụ, lời mời nhân sự hoặc gửi thông báo chỉ vì các thao tác đó cũng gửi email.

Upload mới, cấp URL part, PUT S3, complete/cancel/resume upload, tạo/chạy lại AI, validation-run, export, báo cáo và mọi API nghiệp vụ khác **không được gắn limiter mới hoặc dùng chung quota đăng nhập**. Giữ validation, phân quyền, idempotency, giới hạn dung lượng và điều kiện nghiệp vụ hiện hành; việc loại khỏi rate limit không mở quyền hay bỏ các guard đó.

`CURRENT_VERIFIED`: đã có cooldown/counter nghiệp vụ cho đăng ký OTP và reset mật khẩu; một số route đã có 429 hoặc cố ý trả 202 chung để tránh tiết lộ tài khoản. Kiểm kỹ cơ chế hiện có trước khi ghép limiter mới, không thay toàn bộ lỗi cũ bằng một mã mới. Giới hạn OTP đã lưu trong SQL tiếp tục có hiệu lực sau restart.

`PROPOSED`: ưu tiên rate limiter sẵn có của ASP.NET Core phù hợp project `net8.0`, không nâng framework hoặc thêm Redis/gateway mới chỉ cho gói này. Counter trong process chỉ áp dụng cho một instance và có thể reset khi restart; phải xác minh topology khi lập plan, không tuyên bố quota toàn hệ thống nếu có nhiều replica. Quota bảo mật cần bền vững vẫn dùng cơ chế persistence hiện hành; nhu cầu chia sẻ quota mới qua nhiều instance phải chốt riêng.

Nguồn kỹ thuật: [ASP.NET Core rate limiting](https://learn.microsoft.com/en-us/aspnet/core/performance/rate-limit?view=aspnetcore-8.0). Gói này giảm spam xác thực tại ứng dụng; không phải cam kết chống DDoS từ nhiều nguồn.

### 6.2. Nhóm policy và ngưỡng đã chốt

`TARGET_CONFIRMED`: owner đã đồng ý ba nhóm ngưỡng dưới đây, gồm email xác thực cho đăng ký, đăng nhập và quên mật khẩu. Plan phải ghi cửa sổ/cách hồi quota, burst cho phép, counter và route mapping chính xác để kiểm local đúng các ngưỡng này; không tự đổi ngưỡng sau phép đo. Dùng allowlist theo method/action/route/version, không đặt GlobalLimiter cho toàn ứng dụng và không match rộng `/auth/*`.

| Nhóm | Route/thao tác cần ánh xạ | Ngưỡng `TARGET_CONFIRMED` |
| --- | --- | --- |
| Đăng nhập | `/auth/login`, `/auth/android/login`, `/auth/web/login` | 30 request/phút/IP; thêm 5 request/phút cho cặp IP + định danh tài khoản đã chuẩn hóa. Các alias chia sẻ cùng policy. Không tự khóa tài khoản toàn cục chỉ vì người khác gửi sai mật khẩu. |
| Gửi email xác thực công khai | Đăng ký Reporter, resend OTP, Reporter password-reset request và password-recovery-requests; đối chiếu thêm route OTP đăng nhập nếu có trong inventory | 10 request/phút/IP dùng chung cho nhóm email xác thực; giữ cooldown/counter theo đích hiện hành để không lách bằng đổi endpoint/intent. Không tự bổ sung hoặc đổi ngưỡng theo đích/tổng SMTP ngoài quy tắc đã chốt. |
| Xác nhận OTP/reset | Reporter registration verify, password-reset confirm | 20 request/phút/IP; giữ giới hạn 5 lần thử/challenge theo cấu hình hiện hành, không reset counter khi đổi khóa idempotency. Rà khả năng đổi challenge để lách giới hạn theo đích. |

Renew/refresh token, lấy CSRF/session, logout, polling Notifications/job/dataset, tải ảnh/video Range, đồng bộ offline, health/readiness, OPTIONS và callback/worker nội bộ đều ngoài allowlist. Không thêm policy hoặc quota dự phòng cho các route này trong gói. Không đặt quota theo cả user/IP khiến người đang có phiên hợp lệ bị chặn nghiệp vụ vì đã hết quota đăng nhập.

Không triển khai giới hạn mới cho MinIO/proxy, job nền hay export trong gói này. Cơ chế điều phối worker và điều kiện xử lý hiện hành giữ nguyên.

### 6.3. Khóa đếm và thứ tự xử lý

- Chỉ tính quota khi operation thuộc allowlist. Các alias/version xác thực tương đương chia sẻ budget; đổi token/session hoặc khóa idempotency không tạo quota mới cho cùng thao tác/đích.
- Dùng IP đã xác minh và lớp kiểm theo đích khi phù hợp. Chuẩn hóa email theo identity hiện hành; nếu cần giữ key theo email thì dùng khóa băm có bảo vệ, không log email thô, mật khẩu, OTP, token hoặc toàn bộ URL. Không dùng GUID/query tùy ý làm key không giới hạn; counter có vòng đời và số key hữu hạn.
- Xác minh nguồn IP qua Funnel/proxy trước khi tin `X-Forwarded-For`. Chỉ chấp nhận header từ proxy được cấu hình tin cậy; người gọi không được tự đổi header để nhận quota mới. Không gom mọi người thành một IP loopback hoặc tin header tùy ý để chữa vấn đề đó. Kiểm người dùng chung NAT và IPv6; ngưỡng IP phải đủ cho nhiều thành viên dự án và đi kèm khóa IP + đích để giảm chặn nhầm.
- Gate anonymous thô phải đứng trước password hashing, SQL/SMTP. Chốt thứ tự routing/auth/CSRF/authorization/limiter trong plan; guard chống spam không được làm lộ sự tồn tại tài khoản. Rate limit có thể chặn sớm; dưới quota, lỗi auth/CSRF/validation giữ đúng contract. Không thu hồi phiên hợp lệ chỉ vì đăng nhập bị rate limit.
- Đếm cả request thất bại thích hợp để payload sai không trở thành đường spam miễn phí. Replay trong allowlist vẫn chịu budget HTTP nhưng không gửi lại email hoặc đổi trạng thái OTP nếu chỉ đọc receipt thành công. Khi hết budget HTTP có thể nhận 429; thử lại đúng key sau thời gian chờ vẫn theo contract cũ, không ghi lặp. Replay nghiệp vụ ngoài allowlist không bị limiter mới can thiệp.
- Không giữ hàng đợi HTTP dài; đề xuất không xếp hàng ở lớp admission. Không tạo bảng log vô hạn hoặc thêm quota job nền trong gói này.

### 6.4. Contract khi bị giới hạn và tác động FE/Mobile

`TARGET_CONFIRMED`: người dùng phải thấy thời gian chờ trước khi được thử lại thao tác xác thực bị giới hạn. Đây là thời điểm được gửi request tiếp, không bảo đảm đăng nhập/xác minh thành công.

Contract đề xuất cho gate mới: **429 Too Many Requests**, `application/problem+json`, `code: rate_limited`, `correlationId`, `Cache-Control: no-store`; `Retry-After` và trường body `retryAfterSeconds` cùng biểu diễn số giây nguyên dương. BE tính thời gian từ quota/cooldown phía server; khi nhiều gate đang chặn cùng thao tác, trả thời gian chờ đủ cho các gate tạm thời đã biết. Không dùng thời gian giả mặc định 60 giây cho mọi trường hợp. Gate từ chối trước khi gửi email hoặc tạo tác động xác thực liên quan. `retryAfterSeconds` là contract mới cần ghi rõ trong plan/handoff, chưa phải field đã có trên runtime.

Không đổi máy móc 429 OTP hiện có thành `rate_limited`; chỉ rõ từng mã giữ nguyên/bổ sung trong bàn giao. Password-reset request tiếp tục bảo vệ việc tồn tại tài khoản: gate mới áp dụng đồng đều trước tra tài khoản, còn suppression cooldown theo đích vẫn giữ phản hồi chung hiện hành nếu chưa có quyết định đổi contract. Không trả lý do “email này tồn tại/hết quota thực gửi” cho anonymous.

Yêu cầu hiển thị bàn giao cho FE Web:

- Với `Retry-After: 45`, hiện **“Vui lòng chờ 45 giây để thử lại.”** và nút **“Đăng nhập lại sau 45 giây”** hoặc **“Gửi lại mã sau 45 giây”** đúng action. Đếm về 0, đổi nút về tên thao tác và mở lại để người dùng chủ động bấm. Không tự gửi mật khẩu hoặc gửi lại email khi hết đếm ngược.
- Giữ email, nội dung form và Intent/challenge còn hợp lệ trong phiên hiện tại; không lưu thêm mật khẩu/OTP vào localStorage để giữ countdown. Không xóa phiên/đăng xuất hay refresh token chỉ vì 429. Chỉ khóa thao tác chịu giới hạn, không khóa toàn ứng dụng hoặc chuyển cooldown resend thành cấm verify khi verify còn được phép.
- Lấy thời gian server làm căn cứ; ưu tiên header hợp lệ, dùng `retryAfterSeconds` làm dự phòng, hai giá trị BE phải khớp. Với gửi lại OTP đã có phản hồi thành công, tái sử dụng `resendAfterSeconds` hiện hành. Tính số giây còn lại từ mốc đếm ngược để tab nền không làm timer sai; reload/đổi trình duyệt không được bỏ qua guard server. Nếu thiếu thông tin chờ, hiện thông báo chung và ghi correlation để tra cứu, không tự bịa countdown.
- Phân biệt cooldown với OTP hết hạn/đã dùng/hết số lần thử: các lỗi này tiếp tục theo mã và thao tác phục hồi hiện hành, không hứa mã cũ sẽ hợp lệ khi timer về 0. Countdown thời gian gửi lại mã và thời hạn sống của OTP là hai thông tin khác nhau. Nếu phải xin mã mới thì hiển thị đúng thao tác đó.
- Nếu cần CORS để JS đọc header, expose `Retry-After` cho Origin chính xác qua người phụ trách cấu hình; giữ các header hiện hành như ETag, không mở Origin wildcard với credentials.

Không sửa source FE/APK trong lượt soạn spec. Tác động FE giới hạn ở màn đăng nhập/OTP/khôi phục mật khẩu và handler lỗi xác thực; không thêm countdown/rate limit vào màn upload, AI hoặc export. Kiểm APK hiện tại với 429 ở auth; nếu cần thay đổi Mobile để hiển thị mới thì báo riêng, không tự nâng yêu cầu APK trong gói.

### 6.5. Tiêu chí kiểm và bàn giao rate limit

- Với từng policy xác thực: gọi đủ ngưỡng, ngay ngoài ngưỡng, tại ranh giới cửa sổ và sau khi hồi quota; kiểm đồng thời không vượt admission. Kiểm 429 đủ code/header/body/correlation, thời gian chờ nhất quán và không gửi email/tạo tác động xác thực bị chặn.
- Kiểm cách ly user/IP, IP chung NAT, alias, đổi session/token/idempotency key, header IP giả, key khác hoa/thường/khoảng trắng và thay intent/challenge. Không lộ thông tin tồn tại tài khoản qua lớp gate mới.
- Kiểm phạm vi bằng session hợp lệ: vét hết quota đăng nhập/OTP của cùng IP/đích rồi vẫn gọi được tạo upload, part-urls, complete/cancel/resume, chạy lại AI, export và các API nghiệp vụ hợp lệ. Quota xác thực không được gây 429 ở các API này. Kiểm refresh/session/logout, polling, Range, offline backlog và callback không bị gắn limiter mới; không tự khởi chạy nhiều job AI/export nặng chỉ để kiểm route mapping.
- Kiểm đếm ngược: 45 → 0, tab nền/mở lại, response 429 mới cập nhật thời gian, header/body thiếu hoặc sai, resend thành công có `resendAfterSeconds`, OTP hết hạn/hết lượt và bấm lại sau khi mở nút. Không auto POST khi timer kết thúc và không lưu mật khẩu/OTP để duy trì countdown. Phần hiển thị cần bằng chứng FE riêng khi team tích hợp; BE test không được tính là UI đã chạy.
- Kiểm bộ đếm OTP bền vững sau restart; công bố counter in-memory bị reset và giới hạn một instance. Không thêm kiểm quota job hoặc storage mới vào gói.
- Các test validation thông thường dùng policy test được cô lập hoặc ngân sách thích hợp để 429 không che lỗi đang kiểm. Bộ test rate limit riêng phải bật limiter thật; không chỉ mock kết quả 429. Dùng đồng hồ/fixture kiểm thử phù hợp để kiểm cửa sổ, tránh hàng loạt sleep kéo dài.
- Đo local tải xác thực hợp lệ và burst có giới hạn; ghi request được nhận/từ chối, độ trễ, CPU/RAM, số key và ảnh hưởng luồng. Ghi route → policy → key → cửa sổ/burst → budget → mã lỗi/header/body/thời gian chờ trong cùng ma trận audit. Ngưỡng mục 6.2 đã được owner chốt nhưng chỉ tính triển khai đạt sau kiểm thực tế; hạn mức mới ngoài đó vẫn là `PROPOSED`/`BLOCKED_RULE`. Các route ngoài allowlist ghi không áp dụng limiter mới, không giữ các ngưỡng upload/AI/export ở bản đề xuất trước.
- Log/counter gọn theo policy và kết quả 429, có che dữ liệu và theo rotation/retention hiện hành; không thêm stack giám sát mới. Triển khai có cấu hình và rollback policy theo nhóm API; không tắt OTP guard bền vững, auth/CSRF, validation hay idempotency để khắc phục chặn nhầm.

## 7. Không chỉ kiểm status: kiểm dữ liệu và đường đi tới cuối

Với yêu cầu bị từ chối, đối chiếu trước/sau: entity chính, version, assignment, history, quyết định, outbox, job AI, upload/storage và các side effect liên quan. Không được có thay đổi nghiệp vụ trái phép hoặc công việc downstream được kích hoạt. Audit lỗi, bộ đếm bảo vệ hoặc receipt thất bại được phép nếu contract quy định; không áp quy tắc “không ghi bất kỳ dòng nào”.

Nếu có tác động bên ngoài giao dịch SQL, kiểm việc trì hoãn đến sau admission, hoặc cơ chế bù/dọn đã chốt khi bước sau thất bại. Không suy ra rollback SQL đồng nghĩa multipart hay work item bên ngoài đã được xử lý.

Mỗi nhánh workflow phải chỉ ra **ai xử lý tiếp, đọc trạng thái ở API nào và dùng thao tác nào để tiếp tục/kết thúc**. Một số hành trình bắt buộc đối chiếu:

| Hành trình | Nhánh thiếu/lỗi cần đi hết |
| --- | --- |
| Tạo dự án → bàn giao/tuyến → lịch/khảo sát | Thiếu ngày/tệp/geometry, lịch ngoài cửa sổ; không giao công việc cần dữ liệu chưa đạt. |
| Giao Operator → upload → GPS → AI → PM duyệt | Lỗi clip → bay bổ sung → nộp lại đạt; lỗi hệ thống → retry/recovery; không tạo job cho clip bị chặn và không đóng sai phạm vi. |
| Report/AI → Case/quyết định → Defect | Nguồn chưa rõ/đã xử lý/liên kết nhiều nguồn; không tạo Defect trùng do replay hoặc mất session FE. |
| PM giao đo → Crew nộp → duyệt/đề xuất | Thiếu dữ liệu hoặc không tìm thấy lỗi hiện trường được xử lý theo nghiệp vụ đã chốt. Nếu chưa có quyết định nghiệp vụ thì ghi điểm mở, không tự kết luận đã sửa hay xóa Defect. |
| Normal/Fast Track → sửa → minh chứng → xác nhận/đóng | Thiếu ảnh/số đo, grant bị thu hồi, phát hiện mới, quá hạn; không vượt điều kiện bắt đầu hoặc hoàn tất. |
| Offline/notification → tiếp tục công việc | Đồng bộ muộn, request lặp, lỗi một phần, notification lặp/mất hoặc link nguồn không đọc được. Lỗi thông báo không tự đổi kết quả giao dịch nghiệp vụ. |

“Đã đi hết” không có nghĩa mọi hồ sơ đều phải được sửa thành công. Có thể kết thúc bằng từ chối/hủy/chờ bổ sung đúng nghiệp vụ, nhưng trạng thái phải có lý do và thao tác tiếp theo được chỉ rõ. Retry hệ thống phải có giới hạn và trạng thái khi hết lượt; chờ con người phải có người chịu trách nhiệm và cách tiếp tục, không đặt thời hạn tự hủy mới nếu chưa được chốt.

## 8. Cách chứng minh trên local

1. **Fixture hợp lệ trước:** gọi thành công với đúng actor, role, project, assignment, state và transport. Tạo tài nguyên bằng luồng thật khi cần kiểm producer → consumer trong BE.
2. **Đổi một điều kiện:** giữ fixture còn lại hợp lệ rồi gửi thiếu/sai trường cần kiểm. Một request luôn trả 401 vì chưa đăng nhập không chứng minh payload đã được validation.
3. **Kiểm hợp đồng và tác động:** assert status/body/header, dữ liệu trước/sau và số lần gọi dependency. Với replay/concurrency, kiểm cả số bản ghi và outbox để phát hiện ghi trùng.
4. **Kiểm nhánh phục hồi:** inject lỗi có kiểm soát ở SQL/storage/FFmpeg/AI, kiểm retry, restart và tiếp tục. Không chỉ assert đã nhận request hoặc worker đã được gọi.
5. **Giữ ca hợp lệ:** null/tùy chọn, draft, `PENDING_PM`, legacy được hỗ trợ, offline và request đã thành công gửi lại phải không bị chặn ngoài spec.

HTTP test dùng pipeline thực và fixture SQL cách ly khi cần persistence; mock dependency chỉ chứng minh nhánh tại ranh giới đó. E2E storage/AI thật phải ghi riêng. Tái sử dụng test project, fixture và cách đăng ký lane trong [API CI manifest](../../tests/CI/api-lanes.json); không thêm framework hoặc chạy tải/fuzz không giới hạn. Nếu dùng ca sinh tự động, ghi seed, giới hạn và cách tái hiện.

Lệnh kiểm cụ thể, selector, budget và allowlist file được chốt trong plan sau inventory. Chạy tuần tự các test SQL/video nặng; không ghi test vào DB dùng chung hoặc server. CI xanh chỉ có giá trị với các test thực sự được discovery và chạy trên đúng SHA. Ghi rõ pass/fail/skip/not-run và lỗi môi trường; test bỏ qua không được tính pass.

## 9. Kết quả audit và mức độ xử lý

Kết quả phải có một ma trận có thể kiểm bằng máy, không tạo hàng trăm báo cáo lặp. Mỗi dòng là operation × quy tắc, có: method/route/version/profile; actor/transport/state; field/rule và nguồn thẩm quyền; code guard; ca hợp lệ/vi phạm; test ID và loại fixture; expected status/body/header; tác động bền vững; cách phục hồi; bằng chứng/SHA; mức ảnh hưởng FE/Mobile; người phụ trách.

Trạng thái mỗi dòng:

- `VERIFIED`: có căn cứ và test đã chạy đạt đúng phạm vi công bố.
- `MISSING_GUARD`: có yêu cầu đã chốt, đã tái hiện thiếu/sai guard.
- `MISSING_TEST`: đã thấy guard nhưng chưa có bằng chứng thực thi đủ; không tự coi là bug.
- `BLOCKED_RULE`: thiếu/chồng chéo quyết định nghiệp vụ hoặc tương thích, chờ người có thẩm quyền.
- `NOT_APPLICABLE`: có lý do và nguồn; không dùng để loại route khó kiểm.

Mức ưu tiên đề xuất: **P0** vượt quyền/lộ dữ liệu hoặc ghi sai nghiêm trọng; **P1** thiếu điều kiện làm vượt bước, tạo trùng, mất khả năng phục hồi hay kẹt luồng; **P2** sai contract lỗi/chi tiết trường nhưng không vượt điều kiện. Đánh giá theo tác động thực tế, không tự xếp mọi test thiếu thành lỗi P1.

Phải phân biệt hai kết luận:

- **Audit hoàn tất:** đã kiểm kê và phân loại hết; vẫn có thể còn lỗi hoặc quyết định mở, phải công bố số lượng.
- **Validation đạt theo spec:** toàn bộ quy tắc áp dụng trong danh mục đã có bằng chứng đạt, không còn guard lỗi/test thiếu/quyết định chưa chốt. Hạng mục được owner tạm hoãn vẫn là giới hạn công bố, không gọi là “mọi API đều đạt”.

## 10. Phạm vi sửa, quyền ghi và tương thích

Lượt soạn này chỉ được ghi file spec. Audit, test mới, sửa production và triển khai là các bước tiếp theo sau khi spec/plan được giao; không dùng yêu cầu làm rõ để tự sửa hàng loạt.

Khi lập plan, chốt writer/allowlist theo từng module và đọc các thay đổi mới từ `develop`, bảo toàn dirty paths. EF model/migration/snapshot, DI, contract dùng chung và CI manifest theo người được phân công; quyền Anh trong gói cũ không tự mở rộng sang mọi file của Huy. Không upgrade package, đổi kiến trúc, refactor ngoài phạm vi, reset/seed hoặc sửa dữ liệu để vượt validation.

Sửa nhỏ tái sử dụng guard/domain policy hiện có. Giữ route, ID đầy đủ, payload và semantics cũ đã được chấp nhận. Không sửa hiển thị UUID trong source FE. Nếu phát hiện thay đổi public contract, trường bắt buộc mới, schema, chính sách dữ liệu hoặc điều kiện nghiệp vụ chưa chốt: ghi tác động và dừng **phần sửa phụ thuộc** để owner quyết định; tiếp tục các phần audit độc lập.

FE/Mobile nhận bảng bàn giao theo **API → khi nào dùng → trường/giới hạn → mã lỗi → cách tiếp tục**. Không yêu cầu nâng APK mặc định; nếu thật sự có thay đổi phá tương thích Mobile thì phải trình riêng, không giấu dưới nhãn validation BE.

## 11. Nghiệm thu và tài liệu bàn giao

Để kết luận validation đạt theo spec, cần có đủ:

- Danh mục operation mới và đối chiếu chênh lệch với catalog/Swagger; không còn route chưa phân loại.
- Ma trận tất cả trường/điều kiện đã rà, nguồn căn cứ và điểm chặn; các nhánh workflow có đường xử lý tiếp.
- Chỉ allowlist đăng nhập/OTP/email xác thực có policy chống spam, kiểm local đúng ngưỡng owner đã chốt ở mục 6.2, 429 có thời gian chờ và hướng dẫn đếm ngược cho FE. Có bằng chứng upload/AI/export và các API nghiệp vụ không bị limiter mới chặn kể cả khi quota xác thực đã hết; công bố giới hạn counter một instance và phần UI chưa kiểm.
- Bằng chứng local HTTP/persistence/recovery theo ma trận; test mới thực sự nằm trong CI. Các GET không có payload vẫn kiểm query/header/quyền/projection thích hợp.
- Các sai guard đã được sửa trong phạm vi được giao, có hồi quy và ca hợp lệ; không còn điểm mở bị ghi nhầm là đã đạt.
- Hai lượt tự review: (1) nghiệp vụ/quyền/trạng thái/atomicity/recovery; (2) phạm vi/consumer/compatibility/test registration/tài liệu. Review ngoài được ghi riêng nếu có.
- Báo cáo ngắn gồm SHA, số operation/quy tắc, số verified/missing/blocked/N/A, test pass/fail/skip/not-run, tác động FE/Mobile và giới hạn môi trường.
- Knowledge Space chỉ cập nhật quy tắc hiện hành ở trang liên quan; nhật ký và link bằng chứng vào CHANGELOG riêng. Không chép toàn bộ log test vào nhiều trang. Một bàn giao FE tổng hợp các thay đổi thực tế là đủ.

Spec này chưa có số lượng đầy đủ để ước lượng số task hoặc tuyên bố audit đạt. Không có quyết định nghiệp vụ mở nào cần đoán để **bắt đầu kiểm kê**. Phạm vi, countdown và ngưỡng mục 6.2 đã được owner chốt. Trước khi triển khai limiter, plan cần đối chiếu allowlist với route thực tế, cách hồi quota theo phút, contract 429/thời gian chờ, cooldown email hiện hành, nguồn IP tin cậy và topology instance từ code/cấu hình và số đo. Không tự tăng/giảm ngưỡng, thêm quota SMTP hoặc mở rộng limiter sang nghiệp vụ. Nếu đối chiếu phát hiện cần thay đổi quyết định đã chốt hoặc public contract hiện hành, ghi tác động tại phần phụ thuộc; các điểm chưa rõ phải ghi tên rule/route, căn cứ xung đột, lựa chọn và bước sửa bị phụ thuộc trước khi hỏi owner.

Triển khai Ubuntu không nằm trong lượt làm rõ này. Khi đến gói phát hành, chỉ đưa các phần đã nghiệm thu local qua CI develop/deploy trên SHA cố định và thực hiện theo [SERVER-RULES](../../deploy/server/SERVER-RULES.md). Runtime smoke, UI FE/APK và external integration phải ghi bằng chứng riêng; không suy ra từ local hoặc health 200.

## 12. Trạng thái bằng chứng của bản spec

Đã đọc source/cấu hình/test/catalog và đối chiếu Git để soạn phạm vi. Chưa khám phá toàn bộ runtime routing, chưa tạo/chạy bộ negative test toàn dự án, chưa sửa code, chưa push hoặc cập nhật server trong lượt này. Vì vậy file này là thiết kế audit, không phải báo cáo “tất cả API đã bắt lỗi”.

Hai lượt tự review bản spec đã thực hiện: (1) đối chiếu cơ chế lỗi/catalog, OTP hiện hành và các quyết định GPS, hồ sơ thiếu, replay để tránh đặt điều kiện bắt buộc sai bước; (2) rà phạm vi writer, tương thích consumer, tiêu chí chứng minh và phân biệt audit hoàn tất với validation đạt. Theo quyết định mới nhất, rate limit đã thu hẹp về đăng nhập/OTP/email xác thực, bỏ toàn bộ ngưỡng upload/AI/export; rà điều kiện đếm ngược và phân biệt cooldown với OTP hết hạn/hết lượt. Sau xác nhận “Tôi đồng ý”, cập nhật ba nhóm ngưỡng thành `TARGET_CONFIRMED` và rà bỏ các câu cũ còn coi ngưỡng là chưa chốt; không đổi trạng thái bằng chứng runtime. Kiểm tài liệu: các link tương đối có đích, không có ký tự lỗi hoặc khoảng trắng cuối dòng; `git diff --check` đạt. Không chạy build/test ứng dụng cho thay đổi chỉ có tài liệu. Chưa có review độc lập cho bản spec này; chưa đo/chạy limiter hoặc kiểm UI countdown, nên chưa có bằng chứng triển khai đạt các ngưỡng đã chốt.
