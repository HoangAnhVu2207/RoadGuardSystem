# API validation audit và auth rate limiting — Implementation Plan

> **For agentic workers:** Use `superpowers:executing-plans` task-by-task. Independent audit readers may use `superpowers:dispatching-parallel-agents`; one writer per file. Every task has a spec review and a code/evidence review before completion.

**Goal:** Kiểm kê validation/đường phục hồi API trên develop mới nhất, sửa lỗi có căn cứ trong phạm vi được giao, triển khai limiter xác thực đã chốt, kiểm local rồi phát hành đúng SHA qua develop/deploy lên Ubuntu.

**Architecture:** Lấy routing MVC/EndpointDataSource thật làm danh mục; không dùng số mục Swagger thay tổng API. Tái sử dụng guard và test SQL cách ly hiện hành. Rate limiter chỉ gắn action xác thực được chỉ định; IP budget trước dependency đắt, budget đăng nhập IP + email chuẩn hóa trước password hashing. Không limiter toàn ứng dụng.

**Tech Stack:** ASP.NET Core 8, System.Threading.RateLimiting, xUnit, WebApplicationFactory, SQL Server Testcontainers, PowerShell/Python, Docker Compose Ubuntu hiện hành.

**Spec:** [API-VALIDATION-AUDIT-20261209.md](API-VALIDATION-AUDIT-20261209.md).

## Global Constraints

- Base đã fetch ngày 09/12/2026: `a978b9c0b8b565c77e653339c2902d3f8a470ea0`; deploy trước gói: `b8bb9d3117084d92e231eafab9ddf8ec35128c97`. Nhánh làm việc `codex/anh-drone-gps-validation`; dùng worktree đang cách ly, không đổi checkout khác.
- Bảo toàn file spec chưa commit; không reset/seed/đổi dữ liệu dùng chung. Không upgrade package, migration hoặc refactor ngoài phạm vi.
- Login: 30 request/phút/IP và 5 request/phút/cặp IP + email chuẩn hóa; các alias dùng chung budget. Email xác thực: 10 request/phút/IP chung nhóm. Verify OTP/reset: 20 request/phút/IP, giữ guard 5 lần thử/challenge và cooldown hiện hành.
- Không gắn limiter vào upload/part/complete/resume, AI/retry, export, API nghiệp vụ, refresh/session/CSRF/logout, polling/Range/offline/OPTIONS/worker callback.
- `429 rate_limited`: `Retry-After` và `retryAfterSeconds` nguyên dương, nhất quán, no-store và correlation. Chỉ countdown UI trong hướng dẫn FE; không sửa source FE/APK, không auto POST khi hết đếm.
- Anh là writer gói này và các điểm nối tối thiểu Program/CORS/CI; không sửa DbContext/schema hoặc phần GPS điều hướng Huy đang phụ trách. Không có người thứ hai ghi cùng file. Nếu develop trôi, fetch và tích hợp rồi chạy lại bằng chứng bị ảnh hưởng.
- Audit hoàn tất khác validation đạt: rule thiếu căn cứ ghi BLOCKED_RULE, test chưa chạy ghi NOT_RUN; không gọi mọi API đã đạt từ số test hoặc inventory. Không phát hành sửa đổi chưa có quyết định nghiệp vụ.
- Deploy đã được owner giao trong chat này: backup HDD đã kiểm chứng, pin expected/target SHA, giữ dữ liệu/config/credentials, kiểm tra sau cập nhật và dùng rollback hiện hành nếu activation thất bại. Một việc nặng trên host, không thêm firewall/dịch vụ/lịch hoặc quota SMTP.

## Task 1 — Inventory runtime và ma trận bằng chứng

**Files:** Create `tests/RoadGuardSystem.ApiTests/Validation/ApiValidationInventoryTests.cs`; output local JSON dưới scratch của gói; modify spec phần bằng chứng. No production changes.

**Interfaces:** MVC `ControllerActionDescriptor` + `EndpointDataSource` → method/route/version/controller/action/auth/binding/DTO field attributes/nullability. Loại test controller theo assembly, giữ route health/readiness riêng với profile.

- [ ] Tạo test dùng `CustomWebApplicationFactory` và truy vấn endpoint/action thực; ghi JSON qua biến `RG_VALIDATION_INVENTORY_PATH` chỉ trong local, không tạo endpoint public.
- [ ] Assert danh mục không rỗng, không duplicate identity, action production được đối chiếu đủ; ghi rõ route có cấu hình và action anonymous.
- [ ] Rà mỗi nhóm operation với test nguồn hiện hành; phân biệt annotation/binding và domain guard/SQL, không suy ra nullable là optional trong mọi bước.
- [ ] Chạy test inventory và review: mỗi row có nguồn thật, không có test controller hoặc thông tin secret. Đánh dấu Task 1 hoàn tất chỉ sau output thực.

## Task 2 — Audit guard và producer/consumer theo module

**Files:** Read controllers, DTO, service/repository, tests theo module map; record `planning/development/API-VALIDATION-AUDIT-20261209-findings.md`. Nếu lỗi tái hiện rõ, sửa đúng file vertical slice và test tương ứng, không sửa shared files từ reader.

**Interfaces:** Inventory Task 1 → bảng operation/rule → guard source/test identity → lỗi hoặc giới hạn bằng chứng. Crew/SRT/bay bổ sung/hạn/bảo hành giữ đúng spec, không đặt mandatory sớm hơn bước nghiệp vụ.

- [ ] Reader 1 rà project/GIS/warranty/survey/upload/AI; reader 2 rà report/Case/Defect/inspection/repair/offline/notification/reporting. Mỗi finding ghi request cụ thể, hiện trạng/expected từ spec, stage và tác động FE.
- [ ] Với bug đã có căn cứ, viết regression trước, chạy đỏ đúng hành vi, sửa tối thiểu rồi chạy xanh; giữ positive/replay/authorization/state checks. Không sửa dựa trên suy đoán về business.
- [ ] Rà nhánh error → actor → API đọc → retry/supplement/terminal; lỗi hệ thống không được chuyển thành lỗi nguồn khi chưa xác minh.
- [ ] Review cả hai hướng (thiếu guard và chặn nhầm dữ liệu tùy chọn); tổng hợp mọi row VERIFIED/MISSING_TEST/BLOCKED_RULE/N/A, không giấu phần còn mở bằng test tổng hợp.

## Task 3 — Limiter xác thực và thời gian chờ

**Files:** Create auth-specific options/policy/filter dưới `RoadGuardSystem.API/Authentication/`; minimal edits `Program.cs`, auth controller metadata, `Extensions/DevelopmentCors.cs`, `Extensions/ServerDeployment.cs`; tests `Authentication/AuthRateLimitHttpTests.cs` và test SQL auth khi cần.

**Interfaces:** explicit action → named IP policy; login DTO `Email` → normalized hashed account partition including trusted IP. Existing registration/reset services/counters unchanged. New 429 fields additive.

- [ ] Trước code, viết HTTP regression 6 login cùng account (alias/case/whitespace) → request thứ 6 là 429; email thứ 11 và verify thứ 21 cùng IP là 429 trước service call. Baseline phải đỏ vì chưa có limiter.
- [ ] Dùng limiter tích hợp .NET với cửa sổ 60 giây, queue 0, partition expiry theo cơ chế thư viện; hash key account bằng khóa ngẫu nhiên trong process, không log PII. Đường không có IP không được miễn quota.
- [ ] IP policy chạy sau routing/CORS, trước authentication/dependency đắt; account filter chạy trước Login service/password hash. Dữ liệu binding sai vẫn chịu IP budget; không parse body thô hai lần.
- [ ] Đọc đúng tuyến Funnel/proxy, chỉ trust proxy được xác minh. Không bật trust mọi X-Forwarded-For. Nếu chưa xác minh được client IP, giữ gate phát hành mở thay vì gom cả nhóm vào loopback hoặc cho bypass.
- [ ] Response dùng ProblemDetails có code/correlation/no-store, header/body wait khớp; expose Retry-After với Origin đúng và giữ ETag/Location/X-Correlation-ID.
- [ ] Test concurrency, hết cửa sổ hồi quota, alias/key/session/IP, malformed body, reset anti-enumeration/OTP permanent error, excluded endpoints và CORS. Không test countdown UI bằng mock rồi gọi UI đạt.
- [ ] Self-review scope/auth/side effects, rồi review key lifetime/consumer/compatibility; sửa finding trước Task 4.

## Task 4 — Local verification và CI registration

**Files:** `tests/CI/api-lanes.json` chỉ thêm class/identity từ discovery thật; test code từ task trước; scratch log/TRX, không commit secret/log lớn.

- [ ] Build tuần tự: `dotnet build tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj -v quiet` và test UnitTests. SQL nặng chạy từng lane, không đồng thời nhiều container.
- [ ] Chạy API limiter/inventory trước, auth/OTP/web/bearer positive và hồi quy validation liên quan sau. Test host không chuyên limiter được cô lập cấu hình để không 429 che guard cần kiểm; dedicated suite bật production limiter thật.
- [ ] Chạy API lanes/SQL integration thích hợp với từng sửa đổi; đăng ký discovery thực tế bằng Verify-LaneDiscovery/Verify-ApiLanes. Ghi số pass/fail/skip và vấn đề môi trường, không đẩy deploy nếu guard mới còn fail.
- [ ] `git diff --check`, doc link checker, review diff hai lượt; xác nhận không schema/reset hoặc thay UUID/API nghiệp vụ. Rule còn thiếu bằng chứng công bố trong findings/handoff, không tuyên bố audit validation toàn bộ đạt.

## Task 5 — Knowledge Space, FE handoff và Git/CI

**Files:** `docs/RoadGuard-Backend-Official/05_Security/` trang liên quan, `09_Testing/` hoặc `11_Audit_and_Gaps/` trang hiện có, `CHANGELOG.md`; `deploy/fe-handoff/API-VALIDATION-AUTH-20261209.md`; spec/plan/findings.

- [ ] Ghi hướng dẫn API → giới hạn → 429 → header/body → nút/countdown → tiếp tục; OTP hết hạn/hết lượt không hứa hết timer là verify lại được. Upload/AI/export không đổi limiter.
- [ ] Cập nhật Knowledge Space quy tắc ngắn; log chạy, SHA và bằng chứng chỉ ở spec/findings/changelog, không chép dài vào nhiều trang.
- [ ] Fetch lại develop, bảo toàn remote changes; commit gói local đã kiểm. Push working branch/develop không force, chờ CI đúng SHA; sửa failure phát sinh và kiểm lại affected tests.
- [ ] Chỉ khi develop CI đạt mới fast-forward deploy và kiểm CI deploy đúng SHA; ghi URL và job counts thật. Không coi push là server đã cập nhật.

## Task 6 — Ubuntu phát hành pin SHA và kiểm runtime

**Files:** source release đã kiểm và `deploy/server/update-reviewed.sh` hiện hành; local evidence trong scratch. Không edit trực tiếp release/container.

- [ ] SSH read-only preflight: hostname/current/active/image, tài nguyên/mount backup HDD, maintenance lock, cấu hình proxy/IP cần thiết và tình trạng dịch vụ. Không in secret/whole env.
- [ ] Đối chiếu checksum updater đã kiểm; thực hiện update expected active SHA → target CI xanh, backup verified trên HDD, không migration/data reset trong gói này.
- [ ] Kiểm receipt/image/current SHA, API/AI/SQL/MinIO healthy, data/schema/fingerprint giữ nguyên khi có script hiện hành; health public và auth smoke bounded.
- [ ] Kiểm runtime limiter với tài khoản test không khóa vĩnh viễn: chỉ auth 429 có wait; session hợp lệ đọc API nghiệp vụ vẫn được. Không flood SMTP hoặc tạo hàng loạt upload/AI/export trên DB chung để smoke.
- [ ] Ghi kết quả, downtime/backup/path, phạm vi chưa kiểm UI/APK và handoff FE. Nếu activation/health không đạt, dùng rollback code hiện hành, giữ backup và báo đúng giới hạn.

## Progress

- [x] Fetch origin, xác nhận base và dirty preservation; linked worktree hiện có được giữ nguyên.
- [x] Task 1 inventory. Local framework discovery ghi nhận 347 MVC actions và 349 routes gồm health và readiness có điều kiện.
- [ ] Task 2 audit/fixes.
- [x] Task 3 auth limiter.
- [x] Task 4 local gates.
- [ ] Task 5 docs/Git/CI.
- [ ] Task 6 Ubuntu/runtime.

### Bằng chứng local ngày 09/12/2026

- Build API test thành công trên base `a978b9c0b8b565c77e653339c2902d3f8a470ea0`. `Verify-ApiLanes.ps1` đối chiếu đủ 1.903 test identities trong 261 lớp, với 1.902 bài đạt và một bài MinIO opt-in chạy riêng. Bài chạy riêng đạt 1/1 với MinIO local, bucket private và kiểm truy cập ẩn danh trả 403.
- Lane 8 lần đầu có 10 lỗi thiết lập SQL/Testcontainers. Chạy lại tuần tự trên cùng binary đạt 102/102; lane 9 đạt 120/120. TRX nằm tại `scratch/api-validation-20261209/verified-api-lanes/` và `scratch/api-validation-20261209/minio-provider/`.
- Trên bản vá proxy, 9 lane API đã đối chiếu đủ 1.904 danh tính test với 1.903 đạt, 0 lỗi và 1 smoke MinIO tùy chọn. Lane 3 đạt 186/186 sau khi bổ sung cấu hình ảnh container MinIO và font Unicode cho test export trên Windows. Nhóm auth, CORS và contract đạt 56/56. Kiểm dịch vụ bằng Compose và định dạng hai file C# đều đạt. TRX của bản vá nằm trong `scratch/api-validation-20261209/proxy/`.
- Đây là kết quả của suite hiện có. Các khoảng trống validation theo từng trường và nghiệp vụ vẫn theo [biên bản rà soát](API-VALIDATION-AUDIT-20261209-business-review.md).
- Preflight xác nhận Ubuntu ở `b8bb9d3117084d92e231eafab9ddf8ec35128c97`, health public 200. API Funnel đi qua listener loopback và Docker edge, API nhận peer `172.19.0.1`. Tailscale đang cài đặt ghi đè `X-Forwarded-For` bằng IP kết nối. Limiter mới nhận đúng một IP từ peer cấu hình, dùng chung logic cho hạn mức IP và IP + email, và dùng socket peer khi không có địa chỉ chuyển tiếp hợp lệ. Phát hành theo đúng SHA sau kiểm thử và CI.

Plan self-review: đủ 12 phần spec → Tasks 1–6; shared Program/CORS/CI chỉ Anh ghi; readers chỉ có file audit riêng hoặc báo finding trước giao fix; chưa có bằng chứng runtime/UI mới.
