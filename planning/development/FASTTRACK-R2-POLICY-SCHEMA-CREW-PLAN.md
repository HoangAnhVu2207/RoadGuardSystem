# BE plan – Fast Track R2 policy intent and measurement schema for Crew

## Phạm vi

Đối chiếu phản hồi Mobile với source BE hiện tại. Phạm vi chỉ gồm task/point Fast Track R2, không thay đổi offline cũ, quyền nghiệp vụ, chữ ký, replay, evidence hoặc luồng NORMAL.

## Bằng chứng source hiện tại

| Kết luận | Bằng chứng | Trạng thái |
|---|---|---|
| Task detail đọc `measurementExecutionMode` và `policySetRevisionId` từ `FieldPolicyTaskIntent` | `FieldInspectionWorkflowRepository.ViewAsync` | CURRENT_VERIFIED |
| Khi tạo task có mode, BE tạo `FieldPolicyTaskIntent` trong cùng giao dịch | `FieldInspectionWorkflowRepository.CreateTaskAsync` | CURRENT_VERIFIED |
| Tạo point policy hiện dùng `intent?.Mode ?? MEASURE_ONLY` | `FieldDiscoveryRepository.RecordPolicyPointCoreAsync` | CURRENT_VERIFIED |
| Fast Track thiếu intent có thể rơi về `MEASURE_ONLY` thay vì bị từ chối rõ ràng | nhánh `intent?.Mode ??` trong point record | CURRENT_VERIFIED |
| Point response có `assignmentMode`, `policySetRevisionId`, `flowVersion`, `subjectKind` | `FieldDiscoveryRepository.PolicyViewAsync` | CURRENT_VERIFIED |
| Point response hiện chưa chứa rule đo, checklist và stop conditions | `PolicyViewAsync` chỉ trả snapshot/evaluation, không join `RepairPolicyRevision` | CURRENT_VERIFIED |
| `GET field-policy-sets/{setId}` chỉ trả rules gồm revision ID và scope | `FieldDiscoveryRepository.SetView` | CURRENT_VERIFIED |
| `GET repair-policies/revisions/{revisionId}` hiện chỉ cho PM | `RepairPolicyService.ExecuteAsync` trả 403 nếu role khác PM | CURRENT_VERIFIED |
| Crew chưa có endpoint đọc schema policy revision riêng | controller/service hiện tại | CURRENT_VERIFIED |

## Kết luận kiểm tra

Có hai vấn đề BE cần xử lý.

1. **Invariant mode chưa fail-closed cho Fast Track.** Nếu task là `CONDITIONAL_FT` nhưng thiếu `FieldPolicyTaskIntent`, point có thể được tạo với `MEASURE_ONLY`. Đây là lỗi contract vì Mobile không thể biết task bị hạ mode ngoài ý muốn. BE phải từ chối point với mã ổn định, không tự hạ mode.
2. **Schema policy chưa được phát cho Crew.** Point có thể chứa `POLICY_CONDITIONAL_REPAIR` và `policySetRevisionId`, nhưng chưa trả `defectTypeCode`, `checklistVersion`, `measurements` và `stopConditions`. Mobile không được tự đoán các trường này.

Việc task có `mode: MEASURE_ONLY` đồng thời `measurementExecutionMode: POLICY_CONDITIONAL_REPAIR` không tự động là lỗi. `mode` là mode FIELD/task legacy, còn `measurementExecutionMode` là intent thực thi policy. Cần giữ hai trường riêng và kiểm tra intent/point nhất quán.

## Quyết định triển khai đề xuất

### M0 – Chốt contract

Giữ endpoint tạo và đọc point hiện có. Enrich response policy point bằng projection bất biến:

```json
{
  "flowVersion": 3,
  "assignmentMode": "POLICY_CONDITIONAL_REPAIR",
  "policySetRevisionId": "<uuid>",
  "subjectKind": "ASSIGNED_DEFECT",
  "policy": {
    "policySetRevisionId": "<same uuid>",
    "defectTypeCode": "<from RepairPolicyRevision>",
    "checklistVersion": "<from RepairPolicyRevision>",
    "measurements": [
      {
        "code": "<code>",
        "unit": "<unit>",
        "minimum": 0,
        "maximum": 999999
      }
    ],
    "stopConditions": ["<condition>"]
  }
}
```

Tên trường phải lấy từ DTO/domain hiện có `RepairPolicyRevision` và `RepairMeasurementRule`. Không tạo alias không có trong source.

### M1 – Bảo toàn assignment mode

Trong `RecordPolicyPointCoreAsync`:

- Với task `CONDITIONAL_FT`, bắt buộc có intent mode `POLICY_CONDITIONAL_REPAIR` và policy set đang hiệu lực.
- Thiếu intent, sai mode hoặc policy ID lệch task thì trả 409 với mã ổn định `policy_intent_required` hoặc `policy_intent_mismatch`.
- Không tạo point một phần và không fallback về `MEASURE_ONLY`.
- Với task `MEASURE_ONLY`, giữ nguyên mode hiện tại và không cho START sửa nhanh.
- Giữ hành vi NORMAL hiện có, nhưng nếu NORMAL tự chọn policy duy nhất thì point phải trả đầy đủ policy snapshot và không được làm thay đổi dữ liệu lịch sử ngoài transaction.

### M2 – Projection policy cho Crew

Tạo một projection dùng chung cho point detail và point create receipt.

- Load `FieldPolicySetRevision` theo `PolicySetId`, kiểm project, thời gian hiệu lực, revoked state.
- Resolve từng `FieldPolicySetRule.PolicyRevisionId` đến `RepairPolicyRevision`.
- Chọn revision áp dụng đúng defect type và scope của task/point.
- Trả toàn bộ measurements và stop conditions đã publish.
- Nếu không resolve được policy hoặc revision, trả mã rõ như `policy_snapshot_unavailable`, không trả object thiếu field.
- Crew chỉ được đọc policy thông qua task/point đã được assignment ACTIVE hoặc point thuộc chính Crew. Không mở quyền PM-only policy administration.

### M3 – DTO/OpenAPI

- Thêm DTO response typed cho policy point hoặc typed nested policy projection.
- Cập nhật OpenAPI, ManualSwagger và source evidence.
- Giữ các field cũ và JSON shape tương thích.
- Không cho client gửi measurements/stop conditions vào endpoint tạo point để BE tự tin tưởng. Đây là dữ liệu server-authoritative.

### M4 – Kiểm thử cô lập

Bổ sung test trên SQL cô lập:

1. Conditional FT có intent tạo point thành công, mode và policy revision trùng task.
2. Conditional FT thiếu intent bị 409, không có point.
3. Conditional FT sai policy revision bị 409, không có point.
4. Point response và GET detail chứa đầy đủ checklist, measurements và stop conditions.
5. Measurement rule giữ đúng code, unit, min/max, thứ tự ổn định.
6. Measure-only vẫn tạo/assessment theo luồng cũ và không mở START.
7. Crew khác assignment bị 403/404 theo contract hiện có.
8. Retry cùng Idempotency-Key trả receipt cũ, không nhân đôi point.
9. Revoked/expired policy bị chặn.
10. Regression offline policy snapshot và replay không đổi.

### M5 – Kiểm contract

Chạy build/analyzer, format, diff check, test class bị ảnh hưởng, OpenAPI/ManualSwagger, discovery/manifest và source evidence. Không chạy lại toàn bộ suite nếu delta không yêu cầu.

### M6 – Bàn giao

Soạn handoff Mobile nêu:

- POST point trả mode nào.
- Cách so sánh `task.measurementExecutionMode`, `task.policySetRevisionId`, `point.assignmentMode`, `point.policySetRevisionId`.
- Cách dựng form từ `policy.measurements`.
- Cách hiển thị stop condition.
- Mã lỗi `policy_intent_required`, `policy_intent_mismatch`, `policy_snapshot_unavailable`.
- Không tự suy đoán loại số đo và không cho START khi mode không phải `POLICY_CONDITIONAL_REPAIR`.

## Không làm trong plan này

- Không sửa Mobile/Web.
- Không tự tạo policy revision hoặc checklist nghiệp vụ.
- Không mở quyền Crew đọc toàn bộ policy catalog.
- Không thay đổi offline V1–V4.
- Không cập nhật Ubuntu hoặc dữ liệu production.

## Blocker/giới hạn

Đã triển khai phần invariant và policy projection local. Test HTTP cô lập xác nhận receipt point conditional có schema policy đầy đủ. Chưa cập nhật Ubuntu, Web hoặc Mobile. Case thiếu intent bị chặn ở lớp invariant khi task conditional, nhưng không có fixture production hợp lệ để tạo trạng thái thiếu intent vì database trigger bảo vệ task mode.

## Trạng thái sau triển khai local

- M1 hoàn tất: task `CONDITIONAL_FT` không còn được phép rơi âm thầm về `MEASURE_ONLY` khi thiếu intent.
- M2 hoàn tất: point response có `policySetRevisionId`, `defectTypeCode`, `checklistVersion`, `measurements` và `stopConditions` từ revision đã publish.
- M4 focused HTTP/SQL cô lập đạt `1/1` cho policy schema và `12/12` cho regression point policy với MinIO image được chấp nhận.
- Build API Release đạt trước lượt test. Chưa commit hoặc push trong lượt này.
