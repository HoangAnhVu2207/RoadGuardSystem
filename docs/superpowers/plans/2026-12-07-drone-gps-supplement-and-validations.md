# Kiểm GPS Drone AI và validation nghiệp vụ — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal** · Chặn xử lý AI cho clip khảo sát thiếu GPS, dùng vòng bay bổ sung hiện hành và kiểm dữ liệu bắt buộc tại bước ghi tương ứng.

**Architecture** · Xác minh SRT từ tệp gốc theo từng video trước khi BE tạo job. Worker xác minh sidecar trước khi suy luận. Dùng dữ liệu kiểm GPS để quyết định thao tác nào cần bay bổ sung và phạm vi đã đủ bằng chứng khi đóng khảo sát.

**Tech Stack** · ASP.NET Core, EF Core và SQL Server, MinIO, FFmpeg/ffprobe, AI worker Python, xUnit và pytest.

**Spec** · [Kiểm tra GPS của video khảo sát và dữ liệu bắt buộc](../../../planning/development/DRONE-GPS-SUPPLEMENT-AND-VALIDATIONS.md).

## Điều kiện chung

- Mốc lập kế hoạch là `origin/develop` `31af52e1d9cf767d20cc396d20685486094d69a2`. AI gitlink tại mốc đó là `f928f67bc6a26054d9eace5a2ec1d6200a018d29`. Chạy Task 0 trước mọi thay đổi mã.
- Dùng APK hiện tại, submit bộ dữ liệu theo contract `201`, thông báo bay bổ sung và API nghiệp vụ sẵn có. Web PM có thể cần hiển thị trạng thái đọc thêm và lỗi validation. Gói này bàn giao các thay đổi Web cho FE.
- GPS của clip phải phủ liên tục theo mốc mili giây của video. Clip thiếu GPS ở bất kỳ đoạn nào có 0 job và 0 lần gọi model. PM giao bay lại bằng luồng bổ sung hiện hành. Phần GPS điều hướng Crew thuộc gói của Huy.
- Mỗi task ghi rõ yêu cầu đã kiểm, kết quả mong đợi/thực tế, số đạt/lỗi/bỏ qua, SHA và bằng chứng. Sau khi kiểm đạt, commit theo phạm vi task rồi chuyển tiếp. Task có lỗi thì sửa trong đúng phạm vi và chạy lại. Task phụ thuộc vào kết quả kiểm chưa có tiếp tục ở trạng thái chờ.
- Giữ bản sửa đang có ở từng worktree. Mỗi file dùng chung do đúng người được giao ghi. Ưu tiên bổ sung vào test và CI lane hiện có.
- Chạy các lệnh .NET từ gốc repo. `$unit`, `$integration` và `$api` là các đường dẫn trong đoạn lệnh dưới. Dùng fixture SQL Server riêng nếu test cần SQL, cùng MinIO và worker local khi kiểm xuyên hệ thống.

```powershell
$unit = 'tests/RoadGuardSystem.UnitTests/RoadGuardSystem.UnitTests.csproj'
$integration = 'tests/RoadGuardSystem.IntegrationTests/RoadGuardSystem.IntegrationTests.csproj'
$api = 'tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj'
```

## Trách nhiệm theo nhóm file

| Task | Nhóm file chính | Trách nhiệm |
| --- | --- | --- |
| 1 | `AiVideoSrtExtractor.cs`, `AiVideoTelemetry.cs` | Cận timeline và phủ GPS của SRT. |
| 2 | `AiVideoCoordinator.cs`, `AiVideoWorkRepository.cs`, EF mapping/migration, `SurveyV2Service.cs` | Trạng thái bền vững theo clip, điều kiện tạo job và projection API. |
| 3 | `AiVideoCoordinator.cs`, AI submodule `be_worker_*.py` | Ràng buộc sidecar và làm cho thiếu GPS dừng trước inference hoặc lưu kết quả sai. |
| 4 | `SurveyV2PersistenceService.cs`, task DTO và thông báo sẵn có | Yêu cầu bay bổ sung lặp lại trên đúng nhánh. |
| 5 | `SurveyV2PersistenceService.Completion.cs`, `SurveyV2PersistenceService.PlanCompletion.cs`, `SurveyAssessmentRepository.cs` | Khóa thao tác duyệt/đóng và giải phóng đúng phạm vi sau bổ sung. |
| 6–8 | Phát hiện hiện trường, tạo dự án/lịch và giao đo đạc/sửa | Validation nghiệp vụ tại thao tác ghi tương ứng. |
| 9–11 | Local, Knowledge Space/FE và quy trình release | Bằng chứng kiểm thử, giao tiếp tích hợp và cập nhật Ubuntu. |

### Task 0 · Đồng bộ nhánh `anh` và khóa mốc kiểm thử

- [x] Chạy `git fetch --no-recurse-submodules origin develop anh deploy`, `git rev-parse origin/develop origin/anh origin/deploy`, `git log --left-right --oneline origin/anh...origin/develop` và `git worktree list`. Nếu develop mới hơn `31af52e1`, đọc diff của các file thuộc bảng trên, cập nhật spec/plan nếu hành vi thay đổi và ghi lại SHA vừa duyệt.
- [x] Chạy `git status --short --branch` trong worktree đang mở cho `anh` tại `C:/Users/HoangAnhVu/.codex/worktrees/be-ai-integration/RoadGuardSystem`. Ghi SHA, staged, unstaged và untracked, gồm bản test `AiVideoCoordinatorTests.cs` đang sửa. Tại thời điểm lập plan, worktree review ở `7cbe920c` có 12 mục thay đổi sẵn. Worktree `anh` ở `14a5f845`, chậm 29 commit so với `origin/anh` và có thay đổi. Đối chiếu từng thay đổi chồng lấn với Task 1–11.
- [x] Dùng quy trình worktree của Superpowers khi triển khai. Lưu SHA develop sau khi đối chiếu bằng `$rgDevelopBase = (git rev-parse origin/develop).Trim()`. Nếu worktree `anh` còn dirty, tạo nơi tích hợp sạch dựa trên `origin/anh`, tích hợp SHA đã kiểm và chạy `git merge-base --is-ancestor $rgDevelopBase HEAD`. Giữ checkout `anh` đang dirty để người sở hữu tiếp tục dùng. Chỉ cập nhật remote `anh` bằng push fast-forward từ kết quả tích hợp đã có đủ lịch sử. Giải quyết xung đột nghiệp vụ qua diff của từng bên.
- [x] Ghi người phụ trách các file dùng chung theo `AGENTS.md`. Với schema, chốt người ghi `RoadGuardSystem.Repositories/RoadGuardDbContext.cs`, migration/snapshot và schema Swagger nếu phát sinh. Trong worktree sạch, dùng `git submodule update --init AI/roadguard-ai-engine` và đối chiếu SHA checkout AI với gitlink của HEAD. Xác nhận remote AI có thể nhận commit hoặc có PR tích hợp từ người phụ trách trước khi ghim AI gitlink vào bản phát hành BE.
- [x] Kiểm dữ liệu local bằng `Get-FileHash -Algorithm SHA256` trên 4 clip, các ca GPS lỗi và nguồn gốc. Ghi version trình phát/tách, AI image, mode worker và thư mục kết quả. Chạy baseline các test `AiVideoSrtExtractorTests`, `Anh01SurveyFlowTests` và `FieldDueAtHttpTests` từ SHA đã pin để biết ca nào đã đạt và lỗi môi trường nào tồn tại.

**Điểm kiểm** · SHA develop là tổ tiên của commit triển khai, lịch sử remote `anh` được giữ, các diff có sẵn khớp ảnh chụp trước đó, fixtures đọc được và version tool rõ ràng.

**Kết quả Task 0** · Worktree tích hợp bắt đầu tại develop 31af52e1 và giữ lịch sử origin/anh 158decff. Hai worktree đang sửa được giữ nguyên. Thay đổi đường dẫn temp của test coordinator đã có trong develop. Gitlink AI f928f67b checkout đúng và remote AI cho phép push. Baseline local đạt 19/19 unit và 4/4 HTTP. .NET 10.0.401, Docker 29.6.1 và FFmpeg 5.1.9 dùng để kiểm. Bộ APK và phần ghi file schema dùng chung được xác nhận ở checkpoint tương ứng.

### Task 1 · Kiểm phủ GPS từ video gốc · R1

**Files** · `RoadGuardSystem.Services/Implementations/Processing/Worker/AiVideoSrtExtractor.cs`, `AiVideoTelemetry.cs` cùng thư mục nếu dùng lại kiểu khoảng, `tests/RoadGuardSystem.UnitTests/Processing/AiVideoSrtExtractorTests.cs`, `AiVideoTelemetryTests.cs` cùng thư mục.

**Interface đề xuất** · Thêm `VideoStartMs` cạnh `VideoEndMs` trong kết quả tách dùng nội bộ. Hàm `CoversVideo(IReadOnlyList<AiDroneInterval> intervals, long videoStartMs, long videoEndMs)` nhận các khoảng GPS hợp lệ đã sắp xếp từ parser.

- [x] Thêm các test đỏ cho phủ kín `[0,1000),[1000,2000)`, hở đầu 1 ms, hở giữa 1 ms, hở cuối 1 ms, không có tọa độ GPS hợp lệ, video bắt đầu khác 0 và phần cuối clip 04 chênh 0,375 ms trước khi làm tròn. Phân biệt video/SRT hỏng và timeout/metadata kỹ thuật.
- [x] Chạy `dotnet test $unit --filter "FullyQualifiedName~AiVideoSrtExtractorTests|FullyQualifiedName~AiVideoTelemetryTests"`. Ca khoảng trống phải đỏ trên logic chấp nhận cũ.
- [x] Tính cận đầu/cuối từ video stream đã chuẩn hóa theo cận của extractor hiện hành, dùng `AiWorkerCoordinates.TimestampMilliseconds`. Giữ tách từ tệp gốc đã xác minh trước bản preview. Kiểm interval theo điểm đã phủ, ví dụ:

```csharp
var coveredUntil = videoStartMs;
foreach (var interval in intervals)
{
    if (interval.EndMs <= coveredUntil) continue;
    if (interval.StartMs > coveredUntil) return false;
    coveredUntil = interval.EndMs;
    if (coveredUntil >= videoEndMs) return true;
}
return false;
```

- [x] Chạy lại test và chạy bộ tách thật trên 4 clip hợp lệ cùng 4 clip lỗi. So checksum/mốc với bằng chứng cũ. Lỗi kỹ thuật tạm thời phải tách lại khi retry, kể cả khi lần trước từng sinh output/cache lỗi.
- [x] Commit `feat(ai): require continuous GPS coverage in source video`.

**Điểm kiểm** · 4/4 clip hợp lệ. Các biến thể thiếu SRT, hở 1 giây, hở 1 ms giữa/cuối bị phân loại là lỗi nguồn. Timeout FFmpeg thuộc lỗi hệ thống.

**Kết quả Task 1** · Bản kiểm trước khi sửa có 5 test lỗi. Sau sửa đạt 24/24 unit. Dùng FFmpeg 5.1.9 kiểm 8 clip với mã băm nguồn đã đối chiếu. 4/4 clip đạt và SRT trùng byte. Clip thiếu SRT và 3 clip hở GPS bị phân loại đúng, gồm clip hở 1 ms ở cuối. Clip 04 kết thúc tại 46.421 ms sau làm tròn. Tự review cận timeline, quy tắc không có khoảng hở, tái sử dụng cache và đọc SRT cũ. Nhật ký local ở E:/RoadGuardTestsTemp/drone-gps-task1/results.txt.

### Task 2 · Chặn tạo job và trả trạng thái theo clip · R1

**Files** · `RoadGuardSystem.Repositories/Interfaces/Processing/IAiVideoWorkRepository.cs`, `RoadGuardSystem.Repositories/Implementations/Processing/AiVideoWorkRepository.cs`, `RoadGuardSystem.Services/Implementations/Processing/Worker/AiVideoCoordinator.cs`, `RoadGuardSystem.Repositories/Implementations/Surveys/SurveyV2PersistenceService.Dataset.cs`, `RoadGuardSystem.Repositories/Interfaces/Surveys/DatasetDetailRecord.cs`, `RoadGuardSystem.Services/Implementations/Surveys/SurveyV2Service.cs`, `RoadGuardSystem.DTOs/Surveys/AssessmentDtos.cs`, `RoadGuardSystem.API/Controllers/SurveyV2Controller.cs`. Với thiết kế bảng riêng, thêm entity và migration cộng thêm qua người ghi DbContext/snapshot.

**Interfaces đề xuất** · Khóa kết quả theo `(DatasetId, SourceVideoFileId)`. Từ `PENDING` hoặc `SYSTEM_RETRY`, lần kiểm có thể cho `PASSED`, `SUPPLEMENT_REQUIRED` hoặc `SYSTEM_RETRY`. Lần lỗi kỹ thuật cuối theo budget chuyển `SYSTEM_ERROR`. `PASSED` giữ checksum nguồn và SRT. API trả `videoGpsChecks` gồm `videoFileId`, `status` và `reasonCode`, xem bảng trong spec.

- [ ] Thêm test đỏ trong `tests/RoadGuardSystem.IntegrationTests/Processing/AiVideoWorkRepositoryTests.cs` và `tests/RoadGuardSystem.UnitTests/Processing/AiVideoCoordinatorTests.cs` cho submit có clip hỏng, bộ trộn có clip hợp lệ, hai worker tranh một clip, state giữ qua restart, storage/FFmpeg retry và đếm job/attempt chính xác. Thêm hợp đồng đọc trong `tests/RoadGuardSystem.ApiTests/Surveys/Anh01SurveyFlowTests.cs`, gồm người khác dự án không thấy trạng thái.
- [ ] Chạy `dotnet test $integration --filter FullyQualifiedName~AiVideoWorkRepositoryTests` và `dotnet test $unit --filter FullyQualifiedName~AiVideoCoordinatorTests`. Ghi ca cho thấy hiện có thể tạo job cho clip lỗi.
- [ ] Gắn trạng thái đầu vào giao dịch nộp dataset và outbox hiện có. Tạo lazily cho lượt chạy mới trên clip legacy được chọn. Quét nguồn theo từng clip và khóa theo dataset đang dùng của repo để chỉ tạo job trong cùng giao dịch khi đã kiểm đạt. Replay không xếp lại clip đã kết thúc kiểm. Đặt lại các lần lỗi hệ thống theo cơ chế backoff hiện hành, dùng tối đa 3 lần thử cho lỗi đọc/tách GPS nếu chưa có budget tương ứng. Persist lần thử và thời điểm thử tiếp theo. Chặn từng clip lỗi và tiếp tục clip hợp lệ trong cùng dataset.
- [ ] Trả projection `videoGpsChecks` bằng scope gốc của GET dataset. Làm cho polling thấy status mới bằng `Cache-Control: no-store` nếu ETag hiện hữu chỉ biểu diễn version nghiệp vụ. Giữ GET ETag dùng được với `If-Match` hiện hành. Áp migration trên SQL trống và bản fixture có dữ liệu trước migration bằng test cô lập.
- [ ] Chạy lại hai nhóm test, rồi `dotnet test $api --filter FullyQualifiedName~Anh01SurveyFlowTests`. Kiểm submit vẫn `201` với payload Mobile cũ và lỗi GPS có `0` row `ProcessingJob` lẫn work item. Ghi cách nhận biết lượt lịch sử chưa có state khi đọc hoặc chạy lại.
- [ ] Commit `feat(survey): persist video GPS eligibility before AI admission`.

**Điểm kiểm** · Hai worker không tạo trùng. Clip lỗi nguồn ổn định ở `SUPPLEMENT_REQUIRED`. Lỗi kỹ thuật thử lại theo budget. Android hiện có nhận được response nộp theo contract cũ.

### Task 3 · Worker có đúng sidecar trước suy luận · R1

**Files** · `RoadGuardSystem.Services/Implementations/Processing/Worker/AiVideoCoordinator.cs`, `AiWorkerWireContract.cs` cùng thư mục, `tests/RoadGuardSystem.UnitTests/Processing/AiVideoCoordinatorTests.cs` và `AiWorkerContractTests.cs`. Trong repo AI, thư mục `AI/roadguard-ai-engine/src/api/` có `be_worker.py`, `be_worker_runner.py` và `be_worker_store.py`. Thêm ca trong bộ test worker v2 hiện có của submodule, xác định bằng `rg -l 'publish_telemetry_input|_sidecar_telemetry|AWAITING_INPUT' AI/roadguard-ai-engine/tests` sau checkout đúng AI SHA.

**Interfaces** · Worker v2 dùng `telemetryInput` đã có với trạng thái `EXTRACTED_VALID`, định danh hash/kích thước và input upload; path artifact và version timeline dùng contract hiện hành.

- [ ] Thêm test đỏ với sidecar chưa đến, sai SHA hoặc sai kích thước. Đếm lời gọi model bằng spy để kiểm `0`. Test thứ tự video đến trước sidecar, sidecar hợp lệ đến sau, request lặp và worker restart. Với video hợp lệ nhưng result trả detection ngoài timeline hoặc thiếu GPS, thử lại/ghi lỗi kỹ thuật trên attempt và giữ kết quả đó ngoài danh sách PM.
- [ ] Chạy `dotnet test $unit --filter "FullyQualifiedName~AiVideoCoordinatorTests|FullyQualifiedName~AiWorkerContractTests"` và tại AI root chạy `python -m pytest -q` cho các file xác định bằng `rg`. Kết quả đỏ cần đến từ nhánh tiếp tục xử lý khi thiếu sidecar hoặc kiểm quá muộn.
- [ ] Quản lý tệp và checksum xuyên qua retry. BE chỉ bắt đầu gửi tiếp theo điều kiện sidecar đã được xác nhận và retry với cùng danh tính. Worker kiểm tồn tại, độ dài, SHA và khả năng parse trước lần gọi model đầu tiên, kể cả khi thứ tự upload đảo. Kiểm mapping từng frame theo đúng nguồn SRT. Khi nhận kết quả lỗi timeline, BE không công bố detection hoặc tạo quyết định ngầm.
- [ ] Chạy lại test BE/AI và local worker thật. Kiểm nâng cấp cùng SHA BE/AI. Với job đã được worker cũ bắt đầu, kiểm kết thúc theo lịch sử hoặc drain trước chuyển bản. Mọi lần mới bắt đầu sau chuyển bản dùng quy tắc đầy đủ. Ghi phiên bản protocol đó ở report phát hành.
- [ ] Commit AI `fix(worker): verify GPS sidecar before inference`, publish SHA qua repo AI theo người phụ trách, rồi commit BE `fix(ai): require verified telemetry for worker runs` cùng gitlink đã tải được.

**Điểm kiểm** · Mọi ca thiếu/sai sidecar có `0` lần gọi model. Clip đạt cho ra detection có GPS. Không phát hành gitlink chỉ tồn tại ở local.

### Task 4 · Dùng lại yêu cầu bay bổ sung và thông báo · R2

**Files** · `RoadGuardSystem.Repositories/Implementations/Surveys/SurveyV2PersistenceService.cs`, `SurveyV2PersistenceService.MobileNotifications.cs` cùng thư mục, `RoadGuardSystem.Services/Implementations/Surveys/SurveyV2Service.cs`, `RoadGuardSystem.API/Controllers/SurveyV2Controller.cs` và `tests/RoadGuardSystem.ApiTests/Surveys/Anh01SurveyFlowTests.cs`.

**Interfaces** · `GET /api/v1/datasets/{datasetId}`, `GET /api/v1/survey-tasks/{taskId}`, `POST /api/v1/survey-tasks/{taskId}/supplements`, `If-Match`, `Idempotency-Key` và event `survey.task.supplement_requested.v1`.

- [ ] Thêm test đỏ cho lần đầu lỗi → tạo child A → A nộp lỗi → tạo child B từ A. Cho hai request tạo cùng child gửi gần đồng thời với hai khóa khác nhau. Kiểm PM ngoài dự án, stale version, scope sai, replay đúng và khác payload. Kiểm parent đã hết hạn và thông báo riêng từng child đủ để APK cũ nhận đúng việc.
- [ ] Chạy `dotnet test $api --filter FullyQualifiedName~Anh01SurveyFlowTests` và xác nhận lỗi hiện tại ở ca trùng, truy theo nhánh hoặc lặp bổ sung.
- [ ] Dùng quan hệ `ParentTaskId` và bản ghi supplement có sẵn. Trong giao dịch, xác minh nhánh, phạm vi và version. Dùng một nhiệm vụ đang mở cho cùng vòng GPS và phát đúng một event. Giữ nhánh bổ sung độc lập khi nghiệp vụ cho phép. Lấy task tiếp theo theo nhánh hiện tại, tái dùng field đọc sẵn có trước khi mở rộng DTO. Nếu deadline của parent đã qua khiến APK cũ không thể nộp, dùng thời hạn sửa được theo hành vi khảo sát hiện hành đã kiểm và ghi rõ API/ảnh hưởng vào handoff.
- [ ] Chạy lại nhóm test và kiểm operator chỉ thấy đúng nhiệm vụ, Web có đủ ID/version để gọi API lần hai, nhánh hệ thống không lên nhãn **Cần bay bổ sung**.
- [ ] Commit `fix(survey): reuse existing supplement flow for repeated GPS checks`.

**Điểm kiểm** · Một nhiệm vụ và một thông báo mỗi vòng, có thể nộp và yêu cầu lại trên child. Contract Mobile kiểm bằng fixture và xác minh bằng thiết bị ở Task 9.

### Task 5 · Duyệt, chọn baseline và đóng kế hoạch đúng nhánh · R2

**Files** · `RoadGuardSystem.Repositories/Implementations/Surveys/SurveyV2PersistenceService.Completion.cs`, `SurveyV2PersistenceService.PlanCompletion.cs`, `SurveyAssessmentRepository.cs` cùng thư mục. Test `tests/RoadGuardSystem.ApiTests/Surveys/Anh01SurveyFlowTests.cs` và `DatasetAssessmentEligibilityAcceptanceTests.cs` cùng thư mục.

**Interfaces** · Chốt kiểm ở lệnh ghi assessment pass qua `POST /api/v1/datasets/{datasetId}/assessments`, `POST /api/v1/projects/{projectId}/baseline-selections`, `POST /api/v1/survey-tasks/{taskId}/complete` và `POST /api/v1/survey-plans/{planId}/complete` tại giao dịch tương ứng. Dùng các họ lỗi conflict hiện có, thêm reason code nghiệp vụ `survey_gps_not_ready` hoặc `survey_gps_supplement_required` theo bước.

- [ ] Thêm test đỏ cho dùng dataset pending/lỗi để pass, chọn làm baseline hoặc hoàn thành. Tạo nhánh lỗi → lỗi → đạt với assessment thường để kiểm hoàn thành được. Tạo nhánh sai phạm vi, sai project, sai đường tổ tiên hoặc sibling còn mở để kiểm vẫn bị chặn. Thử close trong lúc clip cuối đang đổi trạng thái.
- [ ] Chạy `dotnet test $api --filter "FullyQualifiedName~Anh01SurveyFlowTests|FullyQualifiedName~DatasetAssessmentEligibilityAcceptanceTests"`. Qua mỗi ca, kiểm DB trước/sau, không chỉ mã HTTP.
- [ ] Dùng một điều kiện kiểm dataset dùng chung ở assessment/baseline/complete. Đọc trạng thái và scope đã lưu theo transaction nhất quán với cập nhật trạng thái clip. Chấp nhận nguồn đang dùng cho hoàn thành khi clip thuộc nguồn đã đạt và scope được phủ đúng lineage. Chỉ coi ancestor lỗi đã xử lý khi hậu duệ được chọn đủ điều kiện của cùng scope. Giữ yêu cầu assessment hiện hành cho child hợp lệ. Lượt lỗi còn đọc được trong lịch sử, kế hoạch sử dụng dữ liệu đã đạt.
- [ ] Chạy lại test. Kiểm Web có đủ lý do để hướng dẫn PM, `plan_unhandled_task_branch` không chặn vì hai lượt lỗi đã được thay thế, và nhánh không liên quan vẫn cần xử lý. Kiểm quyết định và baseline lịch sử vẫn đọc được, replay giữ kết quả đã ghi.
- [ ] Commit `fix(survey): close GPS supplement branches with eligible evidence`.

**Điểm kiểm** · Lần cuối đạt cho phép đi hết quy trình. Dữ liệu pending/lỗi GPS không thể lọt qua API ghi tiếp theo.

### Task 6 · Ảnh trước sửa cho `KEEP_NEW` từ Crew · R3

**Files** · `RoadGuardSystem.Repositories/Implementations/Inspections/FieldDiscoveryRepository.Submissions.cs`, `tests/RoadGuardSystem.ApiTests/Inspections/FieldDiscoveryHttpEvidenceTests.cs` và `FieldDiscoveryHttpAdmissionTests.cs` cùng thư mục.

- [ ] Thêm test đỏ cho thiếu ảnh, ảnh chưa `VERIFIED`, ảnh sai loại/dự án/phát hiện và ảnh chỉ thuộc lần nộp trước. Khớp `409 field_observation_before_photo_required`, `PENDING_PM`, không có Defect và không có quyết định. Ca có ảnh đạt, `LINK_EXISTING`, `REJECT` và `REQUEST_SUPPLEMENT` vẫn dùng contract hiện hành.
- [ ] Chạy `dotnet test $api --filter "FullyQualifiedName~FieldDiscoveryHttpEvidenceTests|FullyQualifiedName~FieldDiscoveryHttpAdmissionTests"`. Thiếu ảnh phải thể hiện khoảng trống hiện hành ở quyết định `KEEP_NEW`.
- [ ] Trước khi giao dịch tạo Defect, đọc ảnh đúng dự án và phát hiện qua `LatestSubmissionId`. Kiểm `BEFORE`, loại ảnh và upload `VERIFIED` bằng đường đọc evidence đang dùng. Gắn mã lỗi đúng HTTP mapper. Dùng cùng transaction để tránh duyệt với lần nộp vừa bị thay.
- [ ] Chạy lại hai nhóm và `dotnet test $integration --filter FullyQualifiedName~FieldDiscoveryFastTrackSqlTests`. PM yêu cầu bổ sung được và Crew nộp lại theo luồng cũ.
- [ ] Commit `fix(inspections): require verified before photo for keep new`.

### Task 7 · Ngày hết bảo hành và lịch · R4

**Files** · `RoadGuardSystem.API/Controllers/ProjectsController.cs`, `RoadGuardSystem.Repositories/Implementations/Projects/ProjectCreationPersistenceService.cs`. Đối chiếu `RoadGuardSystem.API/Controllers/SurveyPlanningController.cs` và đường V2 trong `RoadGuardSystem.Repositories/Implementations/Surveys/SurveyV2PersistenceService.Schedule.cs`. Test `tests/RoadGuardSystem.ApiTests/Projects/P120ProjectCreationTests.cs`, `tests/RoadGuardSystem.ApiTests/Surveys/P122SurveyPlanningTests.cs`, `tests/RoadGuardSystem.UnitTests/Surveys/SurveyWarrantyCalendarTests.cs`.

- [ ] Thêm test đỏ cho payload hiện hành và legacy thiếu/null, đúng tên trường, ngày trước bàn giao `422 warranty_dates_invalid` và cùng ngày thành công. Lịch 1 năm và 2 năm theo tuần/tháng, lệch cuối tháng, lượt tràn cửa sổ dù bắt đầu ngày cuối và dời lượt quá thời hạn. Kiểm lịch legacy và V2 theo route thực tế.
- [ ] Chạy `dotnet test $api --filter "FullyQualifiedName~P120ProjectCreationTests|FullyQualifiedName~P122SurveyPlanningTests"` và `dotnet test $unit --filter FullyQualifiedName~SurveyWarrantyCalendarTests`. Legacy thiếu ngày là ca phải ghi nhận lỗi trước khi sửa.
- [ ] Xác định payload theo discriminator đang dùng. Bắt buộc ngày theo loại payload, bỏ fallback ngày bàn giao trong thao tác tạo và trả mã thống nhất cho ngày hết trước bàn giao tại route tạo. Giữ đối chiếu lịch trong cửa sổ qua rule hiện có. Sửa route tạo/dời nào qua được ca ngoài hạn. Project cũ tiếp tục đọc ngày đã lưu.
- [ ] Chạy lại các nhóm, kiểm body/errors và phân biệt lỗi ngày với lỗi upload PDF theo contract hiện hành.
- [ ] Commit `fix(projects): require warranty end date on creation`.

### Task 8 · Hạn giao mới Normal, Fast Track và đo đạc · R5

**Files** · `RoadGuardSystem.Repositories/Implementations/Inspections/FieldInspectionWorkflowRepository.Business.cs`, `RoadGuardSystem.Repositories/Implementations/Repairs/RepairWorkflowRepository.Producing.cs` và `RepairWorkflowRepository.FieldDiscovery.cs` cùng thư mục để kiểm đường tự động. Đối chiếu entrypoint `RoadGuardSystem.API/Controllers/FieldInspectionWorkflowController.cs`, `RepairPackagesController.cs` và `RoadGuardSystem.Services/Implementations/Repairs/RepairProducerService.cs`. Test `tests/RoadGuardSystem.ApiTests/Inspections/FieldDueAtHttpTests.cs` và `tests/RoadGuardSystem.ApiTests/Repairs/AssignmentExactWireHttpTests.cs`.

- [ ] Thêm test đỏ cho hạn quá khứ, bằng thời điểm nhận, tương lai, offset `+07:00` và cùng instant UTC. Chụp giờ bằng clock fixture hiện có. Thử replay một yêu cầu đã thành công sau khi giờ đi qua hạn, reassign giữ hạn cũ, offline submit và Fast Track sinh từ grant.
- [ ] Chạy `dotnet test $api --filter "FullyQualifiedName~FieldDueAtHttpTests|FullyQualifiedName~AssignmentExactWireHttpTests"`. Ca hạn đã qua hoặc wire code cũ phải thể hiện lỗi trước khi sửa.
- [ ] Lấy thời điểm nhận request một lần, truyền theo clock chuẩn vào câu lệnh ghi. Sau bước đọc receipt replay và trước ghi mới kiểm `if (dueAt <= receivedAt)`, trả `422 due_at_must_be_future` cùng field chính xác. Kiểm trực tiếp mọi route PM ghi hạn mới của từng dòng. Đường Fast Track tự động tiếp tục theo điều kiện hạn của grant. Reassign giữ hạn không đi qua validation tạo mới.
- [ ] Chạy lại filter, regression Fast Track/Offline từ test lane đang dùng, và kiểm đúng HTTP body cho Web.
- [ ] Commit `fix(assignments): reject deadlines at or before receipt time`.

### Task 9 · Kiểm BE + AI thật trên local, Web PM và APK hiện tại · R1–R5

**Fixtures** · Bốn clip `E:/RoadGuardTestsTemp/studio-sup-fixtures/DJI_0162-four-parts/DJI_0162-part-01.mp4` đến `DJI_0162-part-04.mp4`. Bốn clip lỗi tại `E:/RoadGuardTestsTemp/dji0162-gps-gate-28efa380` gồm `no-srt.mp4`, `gap-one-second.mp4`, `gap-one-ms.mp4`, `gap-tail-one-ms.mp4`. Đối chiếu `extractor-results.json`, `policy-results.json`, `worker-gps-results.json` và `worker-results.json` trong cùng thư mục. Các file video và dữ liệu GPS thô ở ngoài Git.

- [ ] Khởi động bộ local phục vụ API, SQL, MinIO và worker thật cùng revision đã tích hợp. Dùng project test riêng với PM và Operator. Ghi SHA/image, FFmpeg, loại CPU/GPU và cấu hình 3 fps của lần chạy để so sánh với bằng chứng cũ.
- [ ] Dùng các API upload và `POST /api/v1/survey-tasks/{taskId}/datasets` theo đường Operator hiện hành. Với 4 clip đạt, ghi số frame đã lấy mẫu, detection, tọa độ và hash SRT. Với các clip lỗi, giữ `201` và xác nhận `0` job, attempt inference, detection. Kiểm bộ trộn clip đạt/lỗi với `videoGpsChecks` phân tách từng file.
- [ ] Chạy lần đầu thiếu SRT → PM giao bay bổ sung A → Operator nộp clip hở GPS → PM giao B → Operator nộp clip hợp lệ → worker trả GPS → PM duyệt/đóng theo luồng hiện hành. Ghi request IDs, task ID, dataset ID, thời gian kiểm SRT, queue, inference và tổng. Kiểm Web PM ở môi trường local và Operator trên APK hiện tại với thông báo, mở nhiệm vụ, upload/nộp lại cả hai vòng. Các kết quả được ghi theo mặt kiểm thực tế, gồm cả trường hợp thiết bị chưa có để test.
- [ ] Mô phỏng lỗi storage hoặc sidecar một lần, kiểm lần sau chạy bình thường. Kiểm budget exhausted và không phát thông báo bay lại. Chạy lại focused tests của Task 1–8 theo phiên bản tích hợp, kiểm cả SQL migration upgrade.
- [ ] Tự review lượt 1 về nghiệp vụ và tương thích. Đi theo upload, kết quả lỗi, thông báo, trạng thái PM, bổ sung, đánh giá và đóng. Review lượt 2 về concurrency, replay, cutover, schema, phân quyền và phạm vi diff. Sửa điểm tìm thấy và chạy lại bộ ảnh hưởng. Ghi riêng review bên ngoài trong PR khi có.

**Điểm kiểm local** · Bằng chứng của bản tích hợp gồm 4 clip thật đạt, ca lỗi không gọi model, hai lần bay bổ sung kết thúc được, ba validation đạt và APK hiện tại vượt smoke. Bản đo nguyên mẫu 224 giây chỉ để đối chiếu.

### Task 10 · Knowledge Space và bàn giao FE

- [ ] Cập nhật các mục đang dùng trong `docs/RoadGuard-Backend-Official/02_Business_Workflows/05_Drone_Survey_and_AI_Processing.md`, `06_Field_Inspection_and_Measurements.md` cùng thư mục và `docs/RoadGuard-Backend-Official/03_API_Contracts/04_Error_Catalog.md`. Sync phần Swagger cục bộ của API thực sự thay đổi theo cơ chế repo. Cập nhật trang Web/AI của Knowledge Space ở repo tương ứng, gồm hợp đồng sidecar cho AI và cách Web theo dõi trạng thái. Thêm ghi nhận kiểm APK vào mục Mobile khi có bằng chứng.
- [ ] Viết `deploy/fe-handoff/DRONE-GPS-SUPPLEMENT-AND-VALIDATIONS-WEB.md` cho PM, Supervisor và thao tác giao Crew. Với mỗi màn, ghi API đọc/ghi, quãng chờ, body/key lỗi, `If-Match`/replay, UI cần sửa và ví dụ clip lỗi → bổ sung A → bổ sung B → đạt. Viết ghi chú Mobile gọn trong bàn giao, ghi APK/version đã thử và kết quả nhận nhiệm vụ, thông báo, nộp lại.
- [ ] Cập nhật log thay đổi riêng của Knowledge Space hoặc thêm `docs/RoadGuard-Backend-Official/CHANGELOG.md` nếu chưa có log active. Mỗi mục log dẫn SHA, biên bản test và FE handoff. Trang nghiệp vụ giữ mô tả hiện hành gọn. Kiểm link và tên field so với response thực tế.
- [ ] Commit theo phạm vi docs và chuẩn bị PR summary gồm SHA BE/AI, rủi ro tương thích, bằng chứng và các kiểm tra bên ngoài còn chờ. Giữ đồng bộ với người ghi file dùng chung.

### Task 11 · Tích hợp `anh` → `develop` → `deploy` và xác minh Ubuntu

- [ ] Sau Task 9 và 10 đạt, đưa commit đã kiểm lên `origin/anh` bằng fast-forward và kiểm gitlink AI tải được. Tích hợp vào `develop`, pin merge SHA, chạy CI trên SHA đó và đánh giá lại khi merge có xung đột hoặc thay đổi hành vi.
- [ ] Khi `develop` đạt, đưa SHA đã kiểm lên `deploy`. Xác minh CI trên SHA `deploy` và kiểm script/quy trình release của server. Tách rõ SHA trên remote, SHA đã stage và SHA đang phục vụ.
- [ ] Đọc `deploy/server/SERVER-RULES.md`, xác định người vận hành và phạm vi release được duyệt. Kiểm preflight, công việc đang chạy và backup trên HDD `/srv/roadguard/backups` có verify SQL/checksum. Sau khi ghi nhận active SHA và target SHA đầy đủ, dùng quy trình `deploy/server/update-reviewed.sh EXPECTED_ACTIVE_SHA TARGET_SHA` hoặc receipt automation tương ứng của release. Bám rollback procedure nếu migration, healthy hoặc smoke lỗi.
- [ ] Xác minh hostname public, container/image và active receipt sau release. Kiểm thật với dữ liệu test được phép. Bao gồm một clip GPS tốt, một clip GPS lỗi, trạng thái GPS trên dataset, API supplement/notification, các validation và đường upload/download hiện hành. Kiểm bằng PM Web theo API, ghi riêng smoke APK nếu thực hiện được trên Ubuntu. Ghi correlation ID, thời điểm giờ Việt Nam và kết quả.
- [ ] Cập nhật handoff và log với SHA runtime, link CI, dữ liệu smoke và các hạn chế thực tế. Bàn giao báo cáo để FE thử các API và màn liên quan theo mốc đã xác minh.

**Điểm kiểm phát hành** · Xác định được SHA Ubuntu đang phục vụ và cả BE/AI hoạt động theo hợp đồng đã thử. Báo cáo FE phân biệt kết quả local, CI, APK và runtime.

## Đối chiếu spec với các task

| Spec | Triển khai | Xác minh và bàn giao |
| --- | --- | --- |
| R1 · SRT GPS phủ kín và xác minh trước model | 1–3 | 9–11 |
| R2 · Bay bổ sung lặp lại tới khi đạt | 4–5 | 9–11 |
| R3 · Ảnh trước sửa của lần nộp mới nhất | 6 | 9–11 |
| R4 · Ngày hết bảo hành và lịch | 7 | 9–11 |
| R5 · Hạn giao mới | 8 | 9–11 |
| Nhánh làm việc, giữ thay đổi sẵn có, kiểm local rồi phát hành và cập nhật Knowledge Space | 0, 9–11 | Hai lượt tự review và receipt tương ứng với từng SHA. |

## Kết quả thực hiện và tự review

Base BE đã đối chiếu là `31af52e1d9cf767d20cc396d20685486094d69a2`. Worker AI `1d101f5bd97c9c0041f98b7b9f2e0c724e11c21f` đã có trên remote AI. Bảng dưới ghi các điểm kiểm đã thực hiện. Checklist phía trên giữ chi tiết cách nghiệm thu từng task.

| Task | Kết quả đối chiếu sau khi thực hiện |
| --- | --- |
| 1 · Đọc GPS | `94f41f97`. FFmpeg kiểm 8 fixture, gồm bốn clip DJI_0162 đạt, một clip thiếu SRT và ba clip hở GPS bị chặn. |
| 2 · Điều kiện tạo job | `ec37ba3a`. Trạng thái từng clip lưu qua outbox SQL hiện hành. Kiểm job bằng khóa theo dataset, replay và retry. Tích hợp thật xác nhận clip hở GPS không có work item. |
| 3 · Sidecar worker | `6900c7d4` cùng gitlink AI mới. Suite AI đạt 91 ca, 3 ca opt-in bỏ qua và 86 subtest đạt. Tự review phát hiện đường dẫn Windows không nhất quán khi PUT cùng sidecar đồng thời. Regression tái hiện `422` và đã đạt sau khi chuẩn hóa cách so đường dẫn. |
| 4 · Bay bổ sung | `0caaef51`. Kiểm API hai lượt liên tiếp, yêu cầu đồng thời, version và replay. Thông báo ở lớp API dùng contract Operator hiện hành. |
| 5 · Duyệt và đóng | `dd8096ad`. Kiểm dataset chờ hoặc lỗi bị chặn. Bằng chứng đã duyệt từ hậu duệ đúng phạm vi được dùng để hoàn tất kế hoạch. Fixture API kiểm kết quả nghiệp vụ bằng trạng thái GPS đã lưu. |
| 6 · Ảnh trước sửa | `f61f90e4`. Kiểm ảnh `BEFORE` thuộc đúng lần nộp mới nhất và đã `VERIFIED`. Hồ sơ thiếu ảnh giữ `PENDING_PM`. |
| 7 · Bảo hành | `5104e8d4`. Kiểm ngày bắt buộc cho hai payload, ngày trước bàn giao và cửa sổ lịch tuần/tháng. |
| 8 · Hạn giao mới | `573e12b6` cùng thay đổi trả `field`. Kiểm mốc bằng và trước thời điểm nhận, replay, mã `422` và hai đường dẫn lỗi. Hồi quy mô phỏng đồng hồ vượt hạn lúc đọc receipt SQL tái hiện 2/2 ca lỗi trước bản sửa. Sau khi chụp mốc ở đầu command, nhóm API liên quan đạt 10/10, gồm đo đạc, sửa Normal/Fast Track, UTC và replay sau hạn. |
| 9 · Local | 71/71 unit, 28/28 API và 61/61 integration SQL trong container cô lập. Kiểm tích hợp thật BE → AI → MinIO → SQL đạt 4/4 clip. Kiểm Web trên trình duyệt và APK trên thiết bị còn chờ. |
| 10 · Bàn giao | Cập nhật Knowledge Space BE, tài liệu tích hợp AI và [hướng dẫn Web](../../../deploy/fe-handoff/DRONE-GPS-SUPPLEMENT-AND-VALIDATIONS-WEB.md). Ghi kết quả theo lần phát hành tại [nhật ký Backend](../../RoadGuard-Backend-Official/CHANGELOG.md). |

- **Tự review nghiệp vụ.** Đối chiếu từ nộp `201` qua kiểm GPS từng clip, lỗi hệ thống, hai lượt bay bổ sung, duyệt và đóng. Xác minh phân quyền theo dự án và mỗi cửa chặn validation trước bước ghi dữ liệu. Bổ sung trường `field` sau khi kiểm lại body của lỗi hạn giao việc.
- **Tự review kỹ thuật.** Đối chiếu đường ghi cùng giao dịch, kiểm khóa theo dataset và attempt của worker, replay, gitlink và triển khai đồng thời BE/AI. Dùng outbox hiện có nên gói này không có migration. Review bên ngoài chưa có bằng chứng trong lần kiểm này.
- **AI thật ở 3 fps.** DJI_0162 clip 01–04 lần lượt đạt 151/169, 136/157, 151/258 và 140/222 khung hình/phát hiện. Tổng thời gian worker đo riêng là 217,73 giây. Bộ đọc GPS của BE ghép được 578/578 khung và 806/806 phát hiện với SRT đã đối chiếu hash. Kiểm tích hợp thật cho cả bốn clip cho cùng số khung và phát hiện. Dataset trộn clip 01 và clip hở 1 ms xác nhận clip lỗi trả `GPS_COVERAGE_GAP` và có 0 work item. Các test tích hợp dùng fixture hình học và khởi tạo upload đã xác minh trong SQL. FFmpeg, worker HTTP, AI, SQL và MinIO chạy thật. Báo cáo cục bộ ở `E:/RoadGuardTestsTemp/drone-gps-task3-worker-smoke-data`, `E:/RoadGuardTestsTemp/drone-gps-vertical` và `E:/RoadGuardTestsTemp/drone-gps-all-clips-4e0cd0d2`.
- **Môi trường.** SQL cấu hình riêng trên máy không chạy, lần xác minh thành công dùng SQL Docker dùng một lần. Các test C# chạy tuần tự để tránh tranh file build. Worker thật dùng Linux container và volume thử nghiệm trên E: đáp ứng dự trữ dung lượng.
- **Kiểm trước phát hành.** BE `1601417210821e9acde91126be8d9d9740f9e774` đạt 1.467/1.467 unit test cục bộ và 23/23 job trên `develop`. Khi rà lại contract từ các test tạo dự án, mã lỗi ngày hết bảo hành trước ngày bàn giao là `warranty_dates_invalid` cho cả hai payload. Trang bàn giao và danh mục lỗi đã được đồng bộ. Các kiểm duyệt qua HTTP dùng fixture SQL cô lập. Chạy lại trên thiết bị Android vẫn chờ thiết bị hoặc emulator.
- **Kiểm lại sau khi chốt mốc giờ giao việc.** `f425f6d9` đạt 1.467/1.467 unit test và 10/10 ca API cục bộ liên quan đến thay đổi. CI `develop` phát hiện sáu trích đoạn nguồn Swagger cần đồng bộ với ba file vừa sửa. Cập nhật đúng các trích đoạn đó, giữ nguyên schema và route. Toàn bộ nhóm `ManualSwaggerContractTests` đạt 42/42 cục bộ.
- **Smoke runtime sau phát hành `3c919858395fbb21dc3efb99500420d37b9c314e`.** CI đạt 23/23 job trên `develop` và `deploy`. Ubuntu phục vụ đúng SHA, các container API/AI/SQL/MinIO healthy, backup HDD `/srv/roadguard/backups/20261207T185546Z` đã kiểm SQL và SHA-256. Public smoke xác nhận anonymous `401`, PM `200`, 6/6 dataset có `videoGpsChecks`, PDF `200`, preview Range `206`, ETag lịch sử giữ nguyên. Luồng exercise dùng Defect thật xác nhận `422 due_at_must_be_future`, clip `gap-one-ms` trả `SUPPLEMENT_REQUIRED/GPS_COVERAGE_GAP` và 0 AI work item, supplement task/notification Operator, clip DJI_0162 đạt `PASSED`, AI `Ingested` và ba ảnh kiểm đều ghép được telemetry GPS. CORS S3 từ `https://localhost:3000` đạt `OPTIONS 204`, `PUT 200`, `Access-Control-Allow-Origin` và `Access-Control-Expose-Headers: ETag`. APK chưa được kiểm trực tiếp. Downtime quan sát khoảng 572 giây, chủ yếu ở bước backup HDD.
