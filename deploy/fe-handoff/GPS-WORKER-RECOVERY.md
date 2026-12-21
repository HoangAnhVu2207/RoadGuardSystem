# GPS/AI worker: phục hồi khi một nguồn bị lỗi

Cập nhật 12/12/2026 (UTC+7). Backend dựa trên `509d17efc86336094dd9cd53032a59cc5a546a16`, worktree `D:/RG-local-cors`, nhánh `codex/signed-field-visit`; revision bàn giao là commit chứa tài liệu này. Owner đã cho phép commit và push thường lên `origin/develop`, không cập nhật nhánh deploy hoặc Ubuntu. Không sửa Mobile. Trạng thái CI của revision mới chưa được xác nhận trong tài liệu này.

## Bằng chứng và giới hạn kết luận

`CURRENT_VERIFIED` từ lần kiểm runtime chỉ đọc trước đó, sự cố ngày 11/12/2026 (UTC+7):

| Mốc | Quan sát |
|---|---|
| 12:01:35 | Backend nhận dataset `d329e2a5-ae64-4a00-b715-47f3435d6f47` |
| 12:01:52 | Cache SRT của video đã có `EXTRACTED_VALID` |
| 12:15:04 | GPS `PASSED` và job AI được tạo |
| 12:15:37 | AI hoàn tất, 23 detections và 18 artifacts |

Trong thời gian chờ, worker ghi 141 lỗi iteration chung; hai dataset cũ hơn tiến triển ngay trước dataset này. `UNKNOWN`: exception gốc gây lỗi lặp lại, do log cũ không lưu loại lỗi hay giai đoạn. Không có đủ bằng chứng để quy lỗi gốc cho SQL, GPS của video hoặc mã hóa Mobile. Không diễn giải khoảng chờ này thành thời gian AI suy luận.

`CURRENT_VERIFIED` qua source và test tái hiện: trước bản sửa, một exception bất ngờ khi chuẩn bị nguồn hoặc commit GPS/job làm kết thúc cả tick. Vòng worker thử lại sau 5 giây, discovery lại chọn nguồn cũ nhất; các nguồn sau có thể tiếp tục bị chặn. Test RED tái hiện cơ chế này, không tái hiện chính xác exception lịch sử.

Nguồn: [`AiVideoCoordinator.TickAsync`](../../RoadGuardSystem.Services/Implementations/Processing/Worker/AiVideoCoordinator.cs), [`AiRealVideoWorker.ExecuteAsync`](../../RoadGuardSystem.API/Workers/AiRealVideoWorker.cs), [`AiVideoWorkRepository.NextSourceAsync`](../../RoadGuardSystem.Repositories/Implementations/Processing/AiVideoWorkRepository.cs). Bằng chứng điều tra local nằm trong thư mục ignored `artifacts/gps-ai-20261211`; không đưa credential hoặc dữ liệu nhạy cảm vào handoff.

## Bản sửa

- Cô lập exception bất ngờ theo cặp dataset/video; tiếp tục tìm video khác, kể cả video khác trong cùng dataset.
- Chờ thử lại nguồn lỗi theo `RetryDelay` hiện có (mặc định 30 giây). Bộ nhớ cooldown được dùng chung giữa các scope coordinator, giới hạn 1.024 mục và tối đa 16 nguồn lỗi bất ngờ trong một tick.
- Cooldown chỉ là tối ưu lịch chạy trong process. Restart làm mất cooldown; SQL transaction, unique identity, lease và fencing hiện có vẫn quyết định trạng thái và chống tác động trùng.
- Bổ sung log an toàn: dataset/video ID, stage, reason cố định, loại exception và HRESULT. Không ghi message/stack của exception, object path, tọa độ, token hoặc payload.
- Giữ nguyên GPS proof, checksum, provenance, geometry/catalog readiness và quy tắc retry/bổ sung GPS hiện hành. Nguồn lỗi hạ tầng bất ngờ không được tự ghi GPS `PASSED` hoặc tự đánh dấu lỗi dữ liệu vĩnh viễn.
- Không migration, đổi route/DTO, cấu hình server hoặc dependency mới. FE/Mobile không cần đổi contract cho bản sửa này.

Nguồn bổ sung: [`AiVideoSourceCooldowns`](../../RoadGuardSystem.Services/Implementations/Processing/Worker/AiVideoSourceCooldowns.cs), [`AiVideoWorkerDiagnostics`](../../RoadGuardSystem.Services/Implementations/Processing/Worker/AiVideoWorkerDiagnostics.cs), [singleton DI](../../RoadGuardSystem.API/Extensions/AiRealWorkerExtensions.cs), [transaction hiện có](../../RoadGuardSystem.Repositories/Implementations/Processing/AiVideoWorkRepository.Transactions.cs).

## Kiểm chứng local trên source cuối

| Kiểm | Kết quả | Bằng chứng |
|---|---|---|
| Unit toàn project | 1.497 passed, 0 failed, 0 skipped | `artifacts/gps-worker-20261212/unit-final/unit.trx` |
| Hai class coordinator/recovery | 36 passed, nằm trong 1.497 ở trên; không cộng thêm | Cùng TRX unit-final |
| SQL thật, Testcontainers sở hữu DB cô lập | 7 passed, 0 failed, 0 skipped | `artifacts/gps-worker-20261212/sql/gps-sql.trx` |
| Build API và IntegrationTests với analyzer | 0 errors; còn warning baseline | `api-build.log`, `sql-build.log` trong cùng thư mục artifacts |
| Discovery SQL | 124 class và 54 method phân lane riêng, đạt | `sql-discovery.log` |
| Manifest | 915 expectedNames không rỗng/trùng; cả 7 identity trong TRX thật có đúng một lane; test mới thuộc lane 9 | `tests/CI/sql-lanes.json` và TRX SQL |
| TRX gate | Đạt riêng cho unit-final và SQL | `Verify-TestResults.ps1` |
| Format/diff | `dotnet format whitespace` các file C# sửa và `git diff --check` đạt | Diff local |

Trước push theo yêu cầu tiếp theo của owner: build project API tests đạt (0 errors), 12 API startup/composition test đạt và TRX gate đạt. Đây là 12 ca riêng, không cộng trùng vào unit/SQL ở bảng trên. Kiểm `dotnet format --verify-no-changes --no-restore` toàn solution, discovery API (262 class) và discovery SQL đều đạt. Năm gate tài liệu/agent/workflow/test-result/test-lane tooling cũng đạt trên snapshot sạch của source chuẩn bị commit; artifact local cũ gây nhiễu discovery tài liệu được giữ nguyên, không sửa gate để bỏ qua. Chi tiết lệnh và giới hạn nằm trong [spec bàn giao](../../planning/development/GPS-WORKER-ISOLATION.md).

Lượt unit đầu có 5 lỗi export vì thiếu biến đường dẫn font, không phải lỗi GPS. Lượt cuối cấu hình `RG_TEST_UNICODE_FONT=C:/Windows/Fonts/arial.ttf` theo môi trường Windows và đạt toàn bộ, không đổi assertion hoặc test export. RED cố ý trước bản sửa có 1 failed, lưu ở `gps-red.trx`; không trộn với TRX của lượt cuối. Không chạy full API/SQL hoặc tuyên bố đối soát đủ 10 lane vì chỉ có 7 SQL case liên quan được chạy.

Các regression bao phủ: một nguồn lỗi không chặn nguồn sau; cooldown qua nhiều scope và hết hạn đúng; lỗi ghi receipt không chặn dataset khác; host cancellation dừng đúng; giới hạn công việc/bộ nhớ; log không lộ dữ liệu; discovery chỉ bỏ đúng video; giữ GPS gate, concurrency/transaction retry và quarantine.

`CURRENT_VERIFIED` chỉ áp dụng cho Backend local/mock và SQL thật theo từng kiểm ở trên. Chưa nghiệm thu Mobile/Android hoặc hiệu năng production. Discovery/claim thất bại toàn cục hoặc nguồn còn thiếu GPS hợp lệ vẫn cần được xử lý theo trạng thái thật; bản sửa không bảo đảm mọi nguồn sẽ thành công hay giới hạn thời gian xử lý cố định. Cần một lượt phát hành riêng trước khi Ubuntu có hành vi mới.

## Tin nhắn sẵn gửi Tùng — chưa gửi

> BE đã bổ sung bản sửa tình huống một video lỗi bất ngờ làm các video sau chờ kiểm GPS/AI. Worker sẽ tạm hoãn riêng nguồn lỗi rồi xử lý nguồn khác; giữ đầy đủ kiểm GPS và điều kiện chạy AI. Unit và SQL regression đã đạt. Chưa triển khai Ubuntu nên runtime chưa nhận bản sửa; chưa nghiệm thu Android. FE/Mobile không cần đổi API contract cho phần này.
