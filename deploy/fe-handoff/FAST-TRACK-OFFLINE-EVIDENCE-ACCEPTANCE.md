# FastTrack Full Signed — nghiệm thu kết quả, giữ giờ gốc chưa xác minh

> Cập nhật tiếp: [Time reconciliation và policy V2](FAST-TRACK-TIME-RECONCILIATION.md) bổ sung mixed sources và delayed signed FINISH. Các giới hạn bên dưới về cả hai event signed/in-window là contract **V1** giữ nguyên. V2 vẫn không chứng thực giờ vật lý hoặc cấp quyền cho new late START.

Ngày 2026-12-07; base `34e8d90382a1a318ebd6655c5f21c76ddbc89676`. Owner yêu cầu xử lý tiếp khoảng thiếu và giao BE tự chọn hướng hợp lý. Đây là **policy nghiệp vụ mới được BE chọn trong phạm vi ủy quyền đó**, thay giới hạn trước chỉ hỗ trợ Hybrid. Không phải owner đã chỉ định từng field, không phải nguồn đồng hồ tin cậy mới đã xuất hiện.

## Phân biệt ba kết quả

| Kết quả | Ý nghĩa |
|---|---|
| COMMITTED / durableAcknowledgment | Thao tác signed đã lưu; chưa phải nghiệm thu |
| TIME_SOURCES_ESTABLISHED hoặc INCOMPLETE | Chỉ tình trạng nguồn thời gian; không phải readiness chung |
| PM ACCEPT theo FT_SIGNED_EVIDENCE_REVIEW_V1 | PM chấp nhận **kết quả theo chứng cứ** của đúng hồ sơ; giờ gốc và việc đáp ứng thời hạn thi công thực tế vẫn chưa xác minh |

Không có cách BE tự chứng minh giờ xảy ra vật lý chỉ từ signature, client timestamp, EXIF hoặc Time Anchor. Chúng không được chuyển thành VerifiedOriginalAt. Code mới **không** triển khai một provider attestation giả. Thay vào đó cung cấp đường nghiệp vụ minh bạch cho hồ sơ Full Signed đủ nguồn: chấp nhận kết quả có ghi nhận rõ hạn chế thời gian. Đây là ngoại lệ tường minh có audit; không thay silent guard của ACCEPT thường, không cấp thêm quyền thi công.

`NORMAL_OFFLINE_EVIDENCE_V1` vẫn chỉ áp dụng NORMAL; Hybrid FT vẫn là luồng ưu tiên cho thao tác chưa xảy ra. Không thêm Supervisor final/approval cho FT.

## FE đọc và quyết định hiển thị

Không có endpoint mới. Crew hiện hành GET API-080 `/api/v1/projects/{projectId}/field-inspection-tasks/{taskId}` → `repairContext.executionTime.fastTrack.offlineReview`. PM GET `/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}` → `executionTime.fastTrack.offlineReview`. Guard project/task/binding và quyền nguồn giữ nguyên; Supervisor không được mở Crew-only repairContext bằng thay role.

```json
{
  "eligible": true,
  "missingReasons": [],
  "currentDecision": null
}
```

Chỉ cho PM hiển thị thao tác review theo chứng cứ khi `eligible: true`, có current submission và vẫn có quyền review. Đây vẫn là preflight; command kiểm lại dưới transaction. Khi không đủ điều kiện, hiển thị missingReasons thật, không tự chọn policy/kéo dài window. `fastTrack.supportedWorkflow: HYBRID` giữ nghĩa cũ (đường không cần ngoại lệ); `offlineReview` là đường bổ sung riêng. `timeReadiness` có thể vẫn INCOMPLETE sau khi review thành công.

## PM chấp nhận kết quả có xác nhận tường minh

`POST /api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/attempts/reviews`

Role PM theo trách nhiệm/duty hiện hành. Bearer hoặc Web cookie opt-in hiện có. Web cookie POST cần `X-CSRF-TOKEN`. Bắt buộc `Idempotency-Key` và strong `If-Match` của **repair item** (PM GET item ETag hoặc API-080 `repairContext.itemVersion`), không dùng task ETag/upload/history ETag.

```json
{
  "fieldSubmissionId": "<current effective submission UUID>",
  "decision": "ACCEPT",
  "reason": "Đã đối chiếu hồ sơ sửa chữa, ảnh AFTER và căn cứ cấp quyền; chấp nhận kết quả với giờ thi công gốc chưa được xác minh.",
  "fastTrackOfflineAcceptance": {
    "basis": "FT_SIGNED_EVIDENCE_REVIEW_V1",
    "evidenceReviewed": true,
    "originalTimeUnverifiedAcknowledged": true,
    "afterEvidenceConfirmed": true,
    "authorizationWindowReviewed": true
  }
}
```

Tất cả bốn xác nhận phải true và reason có ít nhất 10 ký tự chữ/số, tối đa 2000. FE phải cho PM đọc/đối chiếu nguồn trước khi xác nhận; không tự điền cả bốn để chữa lỗi 409. Không gửi đồng thời normalOfflineAcceptance, không dùng policy này cho SUPPLEMENT/NORMAL/Hybrid có thời gian online. Thiếu object mới thì contract ACCEPT cũ vẫn chặn khi thiếu nguồn thời gian.

Success **201** trả DTO cũ `{reviewId,itemId,submissionId,decision,receiptActivation}` và item ETag mới. Retry cùng key/body trả **200** đúng receipt, không ghi/audit/session mới. Khác body cùng key conflict. Khi 409 concurrency, đọc lại nguồn/version, để PM xác nhận rồi gửi key mới; không tự lặp mutation với version khác. Review thành công đưa item sang `Reviewed`; FT final-confirmation vẫn là command PM hiện có, đưa kết quả sang `Confirmed`. Không tự final, đóng Case hoặc phát tiến độ Reporter từ ACK.

## Những guard được kiểm lại

- Đúng current item/binding/assignment/task/obligation, Crew còn membership/quyền, PM còn quyền review. State Submitted, không có review hiện hành và exact effective submission/revision/hash. Supplement không thừa hưởng review cũ.
- Cả START và FINISH là effect signed durable có nguồn lưu đủ chữ ký, canonical hash, envelope, snapshot, actor/device/task/assignment; provenance Uncertain, không đổi attempt timestamps. Chưa đủ cho hồ sơ mixed online/offline dùng policy này; không tự coi mixed là full signed.
- Original authorization gắn đúng Crew/task/assignment/location/policy và first-start đã xác minh. **Server đã tiếp nhận START lẫn FINISH trong original window**; claimed order/time không mâu thuẫn với nguồn lưu. Không kéo dài window; hồ sơ nhập quá hạn không được chữa bằng policy này. Có thể review hồi cứu sau expiry vì không khởi công hay cấp quyền mới, với điều kiện nguồn hiện hành khác vẫn đạt.
- Pinned eligibility và policy hash còn khớp, policy published/non-revoked, coverage mapping REAL_SOURCE đúng scope và nguồn chưa stale, cả tại admission START và hiện tại. TEST_ONLY vẫn không executable.
- Readiness nguồn chỉ còn AFTER_ATTEMPT_BINDING_UNAVAILABLE; BEFORE/AFTER có lineage/file version/hash/owner/purpose/scope đúng; AFTER VERIFIED, POST_REPAIR_CAPTURE và capturedAt đúng thứ tự khai báo. Mọi chứng cứ sai quyền/chưa VERIFIED vẫn bị chặn.
- Time Anchor CONTRADICTORY/SOURCE_INVALID bị chặn. Metadata thiếu hoặc continuity chưa được chứng thực không biến thành verified; PM phải nhận rõ hạn chế này.

## Diagnostics và lịch sử sau quyết định

GET API-080/item giữ `start/finish.verifiedOriginalAt: null`, `timeProvenance: UNCERTAIN`, missingReasons thời gian và `NO_SUPPORTED_PROOF_SOURCE`. Không giả REVIEW_READY. Thêm `fastTrack.offlineReview.currentDecision` gồm reviewId/basis, actor/project/time/reason/confirmations, item/binding/task/assignment/attempt/intake/submission/hash, START/FINISH effect/hash/admission, authorization/eligibility/policy/coverage IDs, original window và server receipt times; **`originalTimeVerified: false`, `executionTimeCompliance: NOT_VERIFIED`**. Không trả private key, token hoặc signed storage URL.

History item `attemptReviews[].fastTrackOfflineAcceptance` giữ quyết định bất biến. Dossier mới chụp các facts theo snapshot hiện hành; không sửa export cũ. Correction/reopen không xóa review cũ: currentDecision không còn hiệu lực được trả null, history vẫn có quyết định để truy vết. Quyền file và metadata kiểm riêng ở các endpoint cũ.

UI trước quyết định: “Đã đồng bộ hồ sơ. Giờ thi công chưa được xác minh. Có thể gửi PM đánh giá kết quả theo chứng cứ nếu đủ điều kiện.” Sau quyết định: “PM đã chấp nhận kết quả theo chứng cứ; thời gian thi công gốc chưa được xác minh.” Không hiển thị giờ đã verified hoặc đạt SLA thi công từ policy này.

## Hồ sơ Full Signed đã đồng bộ trước bản sửa

Không reset, backfill, đổi mode, thêm START/FINISH hoặc sửa receipt. GET đúng item/attempt/submission hiện hành; nếu offlineReview đủ điều kiện, PM dùng command mới trên **chính hồ sơ đó**. Không đòi upload lại ảnh VERIFIED còn đủ nguồn. Nếu policy/coverage/quyền/lineage hoặc original admission window không đạt, giữ nguyên code chặn và phục hồi đúng nguồn/workflow thực tế; không có nút force. Hồ sơ không còn đủ nguồn không được tuyên bố đã giải quyết chỉ vì có đường review mới.

## HTTP/error contract

400 validation_error; 401 credential/session theo contract cũ; 403 access_forbidden/current_review_assignee_required/repair_binding_not_current; 404 not_found/evidence_not_found; 409 concurrency_conflict/idempotency_key_reused và các guard evidence/source hiện có; thiếu header 428 precondition_required.

Code mới 409: fast_track_offline_review_not_applicable, fast_track_offline_review_not_pending, fast_track_offline_binding_stale, fast_track_offline_execution_source_required, fast_track_offline_signed_source_required, fast_track_offline_time_declaration_conflict, fast_track_offline_time_metadata_conflict, fast_track_offline_authority_source_invalid, fast_track_offline_original_window_conflict, fast_track_offline_policy_stale, fast_track_offline_eligibility_source_invalid, fast_track_offline_coverage_stale. ProblemDetails giữ code/correlationId. `repair_review_source_insufficient` cũ vẫn được giữ khi không chọn policy mới hoặc thiếu source khác; không parse message để xác định căn nguyên.

## Triển khai và kiểm chứng

Policy nghiệm thu này không thêm migration: tận dụng JSON append-only của RepairAttemptReview hiện có, thêm field optional vào DTO/readback/history. Không chỉnh original execution records, snapshot hoặc receipt cũ. Backend phải được phát hành trước khi FE gửi field mới; backend cũ Disallow unknown fields sẽ từ chối. FE cũ không gửi policy vẫn giữ hành vi cũ. Không cập nhật deploy/Ubuntu trong task này.

Khi chuẩn bị push, remote develop tiến đến `d38a4b7d8909cb00fcf0757d4826eb5ee93b7b67` (Field Discovery). Đã tích hợp bằng merge giữ lịch sử với commit policy `3fbffa09334ce877637d926373b57b56a4fd001c`. **HEAD tích hợp có migration `20261206200357_CrewFieldDiscovery` của gói đó**, dù riêng policy không cần schema mới. Lượt phát hành sau phải đọc migration/rollback của [gói Field Discovery](FIELD-DISCOVERY-FAST-TRACK.md); không được lấy câu “policy không migration” làm kết luận cho toàn bộ HEAD. FT phát sinh từ delegated discovery vẫn bắt buộc START online, không thuộc đường Full Signed này.

`HISTORICAL` — các lượt ngày 2026-12-07 trước khi tích hợp Field Discovery, trên base nêu trên cộng diff của package này:

| Lượt kiểm | Kết quả riêng từng lượt | Bằng chứng local ngoài Git |
|---|---|---|
| Focused API: ND01, Swagger, anchor, NORMAL offline, FIELD observation | 50/50, 0 skip | `D:/RG-evidence/ft-accept/focused/focused.trx` |
| Sau sửa cuối: FT 2, NORMAL 2, source evidence và Swagger | 6/6, 0 skip | `D:/RG-evidence/ft-accept/last/last.trx` |
| Bổ sung review hồi cứu: original window đã EXPIRED nhưng admission ban đầu hợp lệ | 2/2, 0 skip | `D:/RG-evidence/ft-accept/retrospective/retrospective.trx` |
| Unit: OfflineTimeEvaluator, H4 contract và FastTrackOfflinePolicy | 54/54, 0 skip | `D:/RG-evidence/ft-accept/unit-final/unit.trx` |

Các lượt API có test trùng nhau; **không cộng thành tổng test duy nhất**. Chạy `tests/CI/Verify-TestResults.ps1 -ResultsPath <từng thư mục trên>` đều đạt. API TestServer dùng SQL và MinIO cô lập thật; kiểm Bearer/cookie, thiếu/sai CSRF, role/membership/current authority, source bị thu hồi, stale version, concurrent cùng key (một 201, một 200), một review/audit, replay chính xác, PM final-confirmation, correction và history bất biến. Test hồi cứu đổi TimeProvider của repository cô lập, không chỉnh giờ hệ thống. Trong lúc phát triển, thử sửa binding append-only bị SQL trigger từ chối; đã chuyển negative test sang thay đổi nguồn mutable hợp lệ trong transaction rollback, giữ nguyên trigger/constraint.

Build/analyzer API tests cuối: 0 error, 418 warning; fixture tool: 0 error, 1 warning CA1861 ngoài delta. Không coi build sạch warning. `dotnet format --verify-no-changes --no-restore` đạt; `git diff --check` đạt. Discovery từ assembly cuối qua `Verify-LaneDiscovery.ps1`: 254 class, 0 method tách riêng; API theory identities giữ nguyên nên `tests/CI/api-lanes.json` không đổi. Source excerpt test đạt; đối chiếu nội dung manifest cuối không còn excerpt stale. OpenAPI chỉ cập nhật review operation và 6 schema liên quan; không đổi route/security inventory. Không chạy toàn bộ API/SQL suite hoặc reconciliation đủ mọi lane trong task này.

HTTP TCP thật qua API Docker/SQL/MinIO của stack riêng `rg-signed-99594a4779a5`, case set `evidence-policy-final`, đã chạy bằng source cuối. Signed START/FINISH sync 200; AFTER upload 201 → complete 202 → verifier VERIFIED; submission/intake 201; review mặc định 409; review policy mới 201 và replay 200. Full Signed dừng ở `Reviewed`, giữ UNCERTAIN/null và NOT_VERIFIED. Hybrid vẫn review 201. PM final/correction ở bảng trên được kiểm trong TestServer, chưa qua TCP tool hoặc app Android.

- Full Signed proof task `bd3fd39b-d9c7-4e37-95bf-3646fc2c8ac6`, item `977a6c09-738f-447f-94fc-0176a060cb42`.
- Hybrid proof task `7e5aa172-5a8f-4666-a58a-5f259747d77c`, item `ac210605-ced3-4f6f-b988-a7cba2e9432b`.
- Public manifest riêng: `D:/RG-evidence/ft-time-persistent/manifest.json`; credential/key nằm riêng ngoài Git. `sourceSha` là base, **không phải SHA commit mới**; built dirty-source fingerprint `b327e060356cee9dd68479ed740498035bd54cb31376b4e89e522cef11955a8e`, API immutable image `sha256:1fab605168ff78ae355df2af2b1219c9bb89bea177f0f1bb613fea087ed1c69f`.
- API host `http://127.0.0.1:18204/api/v1`, Android Emulator `http://10.0.2.2:18204/api/v1`, signed storage authority `http://10.0.2.2:19204`; không sửa URL sau ký. Đây là stack evidence riêng; giữ stack app Android cũ và bộ `untouched-mobile`, không reset DB. Dữ liệu tổng hợp có source mapping hợp lệ trong môi trường cô lập; không nhận định tài liệu thực địa thật đã được xác thực.

Self-review 1: rà domain/current authority, original-window admission, signature/evidence/source pin, transaction/replay/concurrency; bổ sung current role/mustChangePassword và boundary tests, giữ thời gian gốc chưa xác minh. Self-review 2: rà DTO/fingerprint cũ, readback/history/correction/export, schema/route/security/source evidence, ownership và diff; giữ optional null fields và cập nhật handoff. Đây là hai lượt tự rà, chưa có external review.

Giới hạn: chưa nghiệm thu Web/Android, chưa kiểm runtime Ubuntu hay CI của commit mới. Policy không giải quyết chứng thực giờ vật lý, không áp dụng mixed online/offline hoặc hồ sơ sync ngoài original admission window/thiếu nguồn hợp lệ. Phát hành backend riêng trước khi FE dùng field mới; kiểm migration của toàn bộ HEAD tích hợp như lưu ý trên.

## Kiểm trên source tích hợp cuối

`CURRENT_VERIFIED`: lượt API cuối `D:/RG-evidence/ft-accept/integrated-api-verified/api.trx` **58/58, 0 fail, 0 skip**, gồm nhóm policy/regression ban đầu, hai class HTTP Field Discovery và hai case migration FIELD trước/sau nâng cấp. Build/analyzer API cuối 0 error, 419 warning; không coi các lượt build incremental 0 warning là toàn source sạch warning. Runner có `RG_MINIO_IMAGE=roadguard-ci/minio:source-pinned` và font Unicode local qua `RG_TEST_UNICODE_FONT`; font không được đóng gói vào Git. TRX gate đạt.

Source evidence được đối chiếu lại theo code mới: sửa 29 vị trí excerpt bị stale do refactor upstream, giữ assertion; 2.523 cặp file/excerpt duy nhất hiện khớp. Discovery assembly tích hợp có 256 class, dùng manifest upstream đã thêm Field Discovery, không nới gate. Format solution verify đạt.

Các lỗi thiết lập đã gặp được phân loại riêng: lượt API đầu thiếu `RG_MINIO_IMAGE` (6 test chưa vào API); lượt sau thiếu font export nên NORMAL đã final nhưng PDF chưa tải được. Cấu hình lại test runner bằng approved MinIO image và font Unicode local, giữ nguyên assertion PDF. Test migration cũ gọi API hiện hành trên schema chưa có `FieldDiscoveryId` nên nhận 500; đã tạo dữ liệu trước nâng cấp bằng SQL theo đúng schema cũ, vẫn giữ native trigger, kiểm version/dữ liệu và toàn bộ HTTP checks sau nâng cấp. Không sửa production để đọc schema cũ.

Catalog seed cũ không khớp migration mới. Đã lấy schema từ SQL cô lập qua `SandboxSeedGuard.ReadSchemaAsync`, cập nhật `sandbox/seeds/v1/table-coverage.json`: 208 bảng, thêm đúng 4 bảng Field Discovery với `NOT_COVERED`, migration mới và structure signature `E846860512265DBD8CD8B57C8CB66F4194F06E2BE62A714B83DD031348D39928`. Không bỏ schema guard/seed marker, không tự seed workflow discovery. Kiểm schema/rollback 1/1 và seed isolation/marker/replay/preserve-developer-edits 9/9 đạt (`ft-accept/schema-catalog`, `ft-accept/integrated-seed`). SQL Field Discovery execution/migration 3/3 đạt (`ft-accept/integrated-sql`), unit tích hợp 79/79 đạt (`ft-accept/integrated-unit`). Các nhóm này khác nhau; không cộng trùng với các lượt trước tích hợp.

Stack evidence cũ `rg-signed-99594a4779a5` giữ data/volume/private state nhưng API không khởi động sau khi schema thay đổi vì catalog/immutable seed marker cũ; không nhận manifest cũ là runtime mới. Tạo state/ports mới để kiểm source tích hợp, theo [hướng dẫn fixture](../mobile-signed/README.md). Stack Android trước đó `rg-signed-e934dc245be7` không bị thay đổi.

TCP proof tích hợp d38a4b7d: stack `rg-signed-a61655a23256`, private state `D:/RG-evidence/ft-accept-integrated-persistent`, case set `evidence-integrated-final`. Full Signed task `8403a78b-2648-4e45-b340-4bc08f7bd96f`, item `d662c6ea-3d61-4f22-b448-04362c232b7f`: sync START/FINISH 200, AFTER complete 202/VERIFIED, review thường 409, policy 201/replay 200, Reviewed và NOT_VERIFIED. Hybrid task `3c87995f-ce9a-43b8-b2b6-bd6b6cd1b4d1`, item `32316526-661d-448e-ae17-d1d512462fa6` vẫn review 201. Public manifest giữ riêng; credentials/key không ở Git. API host/emulator `http://127.0.0.1:18205/api/v1` / `http://10.0.2.2:18205/api/v1`, storage `http://10.0.2.2:19205`. Image `sha256:2926208bb47b5278fbf47914e7bad4b684b2b78150699f3d012637ddb3d9adfa`, revision label là parent `3fbffa09`, exact dirty-source fingerprint `bd44530b8ca63dd44333baebfb16154bdde40ae57f39f403b61e2fb5190ac48f`. Không nhận đây là binary của commit phát hành tương lai. Log `D:/RG-evidence/ft-accept-persistent-integrated-journey.log`; bộ `untouched-mobile` còn nguyên, app giữ private key riêng.

### Tích hợp remote 158decff và binary cuối

Remote tiếp tục có `158decff81ddc3b18fbf24fc703903a0efbb8cc4`, gồm các sửa schema/catalog tương đương và chuyển helper vào partial migration. Đã merge giữ lịch sử, đối chiếu **5 SQL string literals giữ nguyên**, giữ nội dung policy/source excerpts và catalog cùng schema đã kiểm; giữ thêm assertion upstream về measurement type 5. Các kiểm migration/route catalog/seed coverage khác của upstream được giữ. Migration ID và schema signature không đổi, không sửa migration SQL để né guard.

Build/analyzer source cuối: API 0 error/658 warning, SQL tests 0 error/453 warning; unit focused 79/79 và format solution verify đạt. Source excerpt đối chiếu vẫn 2.523 cặp khớp; discovery vẫn 256 class. Không cộng các lần chạy lại với bảng trước.

Lượt chạy đồng thời Docker build/API/SQL gặp SQL command/transport timeout trong fixture migration/cleanup: API 57 pass/5 fail; SQL 11 pass, 3 ca lỗi setup kèm 3 kết quả cleanup lặp identity. Đây không phải 17 test độc lập và không phải một lượt gate PASS. Giữ nguyên TRX `ft-accept/last-merge-api/api.trx`, `ft-accept/last-merge-sql/sql.trx`. Sau khi build kết thúc, chạy riêng đúng SQL Field Discovery/migration **3/3, 0 skip**, TRX gate đạt tại `ft-accept/last-merge-sql-isolated/sql.trx`, không đổi source/timeout/filter sở hữu lane. Các lỗi đã vào `IdentitySqlServerFixture.InitializeAsync` hoặc cleanup, không đạt tới assertion nghiệp vụ. API được kiểm lại trên cùng source với MinIO/font đúng và không chạy Docker build đồng thời.

`CURRENT_VERIFIED` TCP trên image rebuild từ source cuối: case set `evidence-last-merge` hoàn tất, log `D:/RG-evidence/ft-accept-persistent-last-merge-journey.log`. Full Signed task `a94c4d5f-8ec1-4bfe-9add-4ee628ade974`, item `d32d1adb-42bb-4db3-b931-d730cb3586d4`; Hybrid task `3246c556-4bc6-4bc9-8b10-0ce142faa673`, item `9326d996-dd28-414f-9ca1-7082fe33ab58`. Cả hai review 201 → Reviewed; Full Signed replay 200, originalTimeVerified false/NOT_VERIFIED, guard ACCEPT thường vẫn 409. Upload AFTER dùng signed capability nguyên vẹn, complete 202 và verifier VERIFIED. Tool không final/correction; các bước đó thuộc HTTP TestServer đã nêu.

Immutable API image **`sha256:eb05a3121e6af090b2decc4fc37371854b0db3c6b92d3a91a1c3f3ed5bf31507`**; revision label `2225356a7b159483fb35590e7833fec9c2ff7f79` là parent lúc build, exact working-source fingerprint **`9af51c38126a5418974313a5e9ecadd5760156d69ef0d033c99a126d49f63f1b`**, không giả là SHA commit cuối. State/ports vẫn `ft-accept-integrated-persistent`, 18205/19205; Start lại giữ nguyên catalog marker/data/keys và bộ untouched-mobile, không reset. Thêm bộ mới bằng `./scripts/Mobile-SignedFixture.ps1 -Action AddCases -StateDirectory <private-state> -CaseSet <new-unique-name>` trên source tương thích; cleanup riêng theo ownership trong README, không chạy cleanup trong task này.

Self-review sau tích hợp: rà lại guard online START cho delegated discovery, FT/NORMAL khác policy, current authority/source pins, receipt/fingerprint và dữ liệu cũ; rà tương thích migration/catalog/fixture, docs/source evidence và binary source-tree. Không có external review hoặc nghiệm thu Android/Web/Ubuntu. Nhánh deploy được quan sát từ remote đã chuyển lên 158decff bởi lượt khác; task này chỉ push develop, không thao tác deploy/server và không kết luận runtime từ remote ref.

**Kết quả cuối trên source tích hợp 158decff + policy:** API **62/62, 0 fail/skip** (`D:/RG-evidence/ft-accept/final-verified-api/api.trx`, 4,1779 phút), unit **79/79** (`ft-accept/last-merge-unit/unit.trx`), SQL Field Discovery/migration chạy riêng **3/3** (`ft-accept/last-merge-sql-isolated/sql.trx`); từng TRX gate đạt. Lượt API sạch đã kiểm lại đủ cả 5 ca từng timeout, đồng thời kiểm các test migration/route catalog mới nhập, NORMAL, FT, anchor, FIELD observation, Swagger và source evidence. Không cộng các vòng trước vào các con số này. Các 11 test SQL khác từng đạt trong lượt mixed được giữ như bằng chứng riêng; không tuyên bố lượt mixed SQL là xanh hoặc đã chạy lại full SQL suite. Final source chỉ thay docs sau lượt build/test cuối; CI mới, external review và triển khai chưa xác nhận.
