# Fast Track offline P0 — Khôi phục hồ sơ khi chờ BEFORE qua hạn

Status: ASSIGNED. Writer: Anh trên `anh-review`. Base develop: `b706a5f31869a48c2e0f6719b235eed13cbb1f8f`. Worktree `D:/RG-anh-review` sạch trước thay đổi. Assignment: yêu cầu ngày 10/12/2026, tài liệu ROADGUARD_BE_FASTTRACK_OFFLINE_PROPOSAL, mục 4 và ma trận mục 7.

## Goal and sources

- TARGET_CONFIRMED — Sửa P0 bằng đường Late Claim hiện hành. START chính thức tiếp tục tuân thủ cửa sổ quyền gốc. Phạm vi implementation gồm offline sync, START Fast Track, kiểm nguồn Late Claim và hồi quy HTTP/SQL. Không cập nhật quyền tác nghiệp P1.
- CURRENT_VERIFIED — Trên base, batch ký có assessment/START/FINISH được admission lúc expiry trừ 2 phút. BEFORE xác minh lúc expiry cộng 1 giây. Replay commit assessment nhưng START conflict và FINISH chờ. POST Late Claim trả 409 `late_claim_source_invalid` thay cho 201.
- Contract nền: [Late Claim](../../deploy/fe-handoff/FAST-TRACK-LATE-CLAIMS.md) và [đối soát thời gian](../../deploy/fe-handoff/FAST-TRACK-TIME-RECONCILIATION.md).

## Behavior and data

- API sync và tạo/nộp/xét Late Claim giữ route và DTO. Scope theo dự án, nguồn signed, Crew, device, snapshot, item, assignment và binding. Kiểm revoked device/policy cho nguồn recovery mới khi tạo hồ sơ. PM trong scope duty xử lý hồ sơ bằng quyết định hiện có.
- Trước hạn, thiếu ảnh BEFORE để assessment chờ. Sau khi ảnh VERIFIED, replay cùng batch. Nếu lần apply START có đủ prerequisite hiện hành và vướng expiry, vẫn rollback effect và ghi căn cứ nội bộ trong kết quả conflict append-only. Timestamps admission/nhận và dữ liệu kết quả cũ giữ nguyên. Áp dụng cho direct signed sync, không mở delegated execution.
- Late Claim yêu cầu đúng result/admission/batch/origin, conflict ghi lúc đã hết hạn, chưa có ACK hay START chính thức. Luồng đến lần đầu sau hạn dùng quy tắc cũ. ACCEPT_RESULT_ONLY chỉ ghi nhận kết quả ngoại lệ, giữ trạng thái sửa chữa và provenance gốc.
- Mã nguồn giới hạn trong repository Offline/Repairs và exception nội bộ, hai phần test ND01 HTTP cùng tài liệu. Không cần EF model, migration, endpoint hay quyền mới.

## Acceptance and handoff

- Hồi quy HTTP dùng SQL Server và MinIO cô lập, điều khiển thời gian, dùng upload offline thật và kiểm readback; thêm ca stop condition, policy/device bị thu hồi. Kiểm SQL transaction/rollback, replay, quyền, Normal và Field Discovery bằng suites liên quan.
- Review 1 kiểm hành vi và phạm vi owner. Review 2 kiểm transaction, guard, compatibility và diff sau test. Ghi kết quả thực thi trong bàn giao FE.
- P1 vẫn chờ owner chốt quyền cấp trước, cửa sổ tác nghiệp và tiếp nhận, revoke/reassign, safety conditions và provenance. Web/Android và runtime Ubuntu cần nghiệm thu sau khi nhánh được phát hành.

## P1 chờ quyết định nghiệp vụ

| Phương án | Quyết định cần có |
|---|---|
| A — P0 hiện tại | START vẫn tính hạn khi BE áp dụng. Crew dùng Late Claim cho hồ sơ ngoại lệ đủ căn cứ. |
| B — Tiếp nhận hợp lệ trước hạn | Chốt điều kiện admission, hạn hoàn tất dependency và cách xử lý khi quyền bị thu hồi trong lúc chờ. |
| C — Cấp quyền offline trước khi đi hiện trường | Chốt phạm vi thiết bị/assignment, cửa sổ thi công và nộp hồ sơ, thu hồi quyền, stop conditions và cách đối soát khi giờ gốc chưa được xác minh. |

## Tự rà soát

1. Nghiệp vụ và contract — Đối chiếu START/FINISH, source signed, role Crew/PM, kết quả ngoại lệ và giao thức replay. Bản vá dùng lại API và trạng thái hiện hành. Trường hợp vướng stop condition trả nguyên nhân eligibility.
2. Dữ liệu và khả năng phục hồi — Đối chiếu kết quả append-only, transaction apply/rollback, kiểm điều kiện ACK và canonical START, kiểm guard khi tạo hồ sơ. Dấu nội bộ được lọc khỏi readback sync, batch và origin. Không cần migration.

## Kết quả kiểm thử local

- Build solution thành công. Bộ Unit đạt 1.469/1.469. Bộ SQL tích hợp theo phạm vi ND01, Field Discovery, H3 và H4 đạt 171/171.
- HTTP với SQL Server và MinIO cô lập đạt 37/37, gồm 14 ca ND01 và 23 ca Field Discovery. Ca P0 xác nhận BEFORE `VERIFIED` sau hạn, assessment có ACK, START không có ACK, FINISH chờ và PM chấp nhận hồ sơ ở `ACCEPTED_RESULT_ONLY`.
- HTTP Normal closeout đạt 10/10 khi cấu hình font Unicode của bộ test. Lượt thiếu font trả `export_not_ready` khi đọc PDF.
- Ubuntu, Mobile/Web và review độc lập chưa được xác minh trong gói này.
