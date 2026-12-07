# Vị trí nhiệm vụ Crew — GPS nguồn và điểm Defect

Owner giao triển khai ngày 07/12/2026. Bản sửa source sau baseline BE `1591721595c13988aa1960ad16176ece20aa70eb`; chưa cập nhật production trong task này. Mobile consumer trong checkout `FE_Drone_Mobile`, baseline `8be398ad266e09a1018048951f87df2b7990bd5b`. Không có migration/backfill, không đổi GPS đã lưu.

## Vấn đề và hành vi mới

Web có thể hiển thị GPS ảnh Reporter hoặc tham chiếu Drone, trong khi `Defects.Geometry` vẫn null. Trước đây Crew chỉ nhận `defectTarget` từ geometry nên không có điểm để mở bản đồ/dẫn đường. Bản sửa bổ sung nguồn vị trí tối thiểu vào **GET chi tiết của Crew được giao nhiệm vụ**, không mở quyền đọc API nguồn PM hoặc telemetry Operator.

`GET /api/v1/projects/{projectId}/field-inspection-tasks/{taskId}` với Bearer Crew, membership và assignment hiện hành. GET không cần CSRF. Luồng cookie hiện hành giữ nguyên. Không dùng task list để suy ra thiếu GPS.

```json
{
  "defectTarget": null,
  "locationReferences": {
    "items": [{
      "sourceKind": "REPORT",
      "sourceId": "11111111-1111-4111-8111-111111111111",
      "evidenceId": "22222222-2222-4222-8222-222222222222",
      "fileId": "33333333-3333-4333-8333-333333333333",
      "source": "CAPTURE",
      "positionMeaning": "PHOTO_CAPTURE_REFERENCE",
      "longitude": 106.5,
      "latitude": 10.5,
      "accuracyMeters": 12,
      "capturedAt": "2026-12-07T00:00:00Z",
      "timestampMs": null,
      "sourceVersion": null
    }],
    "hasMore": false,
    "version": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
    "unavailableReason": null
  }
}
```

Ví dụ trên là dữ liệu tổng hợp minh họa. `version` thực tế do server tính SHA-256 từ projection và scope hiện hành, không phải hằng trên. `defectTarget` giữ nguyên nghĩa: Point Defect thuộc project/route task, chuyển được sang WGS84. Không lấy ảnh hoặc GPS thiết bị thay cho trường này.

## Ý nghĩa trường

| Trường | Contract |
|---|---|
| `sourceKind` | `REPORT`, `AI_DETECTION`, `FIELD_OBSERVATION`; các nguồn đang liên kết đúng project/Defect/task route |
| `sourceId` | ID hồ sơ nguồn; `evidenceId`/`fileId` để đối chiếu nguồn, không tự cấp quyền tải file |
| `source` | Provenance lưu từ metadata như `CAPTURE`, `MANUAL`, `EXIF`, hoặc `DRONE_REFERENCE_EMBEDDED_SRT`/`PAIRED_SRT`/`EXTERNAL_SRT`/`OPERATOR_ESTIMATE` |
| `positionMeaning` | `PHOTO_CAPTURE_REFERENCE` hoặc `DRONE_REFERENCE_NOT_GROUND_LOCATION`; GPS Drone không phải điểm hư hỏng trên mặt đường |
| `longitude`, `latitude` | WGS84; thứ tự GeoJSON/marker là `[longitude, latitude]` |
| `accuracyMeters` | Sai số ảnh được ghi nhận, nullable; không bịa sai số cho Drone |
| `capturedAt`, `timestampMs` | Thời gian khai báo ảnh hoặc mốc frame để truy nguồn; không chứng minh giờ thi công |
| `sourceVersion` | REAL AI source version đã validate, gồm lineage artifact/telemetry; có thể null cho nguồn ảnh |
| `version` | Phiên bản nội dung vị trí **riêng**, không thay task ETag hoặc RepairItem If-Match; thay GPS nguồn có thể đổi version dù task ETag không đổi |
| `hasMore` | Tối đa 20 hồ sơ nguồn và 64 điểm; true nếu kết quả chưa đầy đủ. Cần đối chiếu thêm với PM; không tự suy ra các nguồn còn lại không có GPS |
| `unavailableReason` | `source_not_ready` nếu thiếu scope/nguồn phù hợp; `location_source_unavailable` nếu dependency/bytes/proof chưa đọc được. Có thể vẫn có một phần điểm hợp lệ |

Không tự gộp/average/chọn một ảnh để thành vị trí chính thức. Nhiều tọa độ giữ thành nhiều điểm riêng. Không bổ sung email, nội dung phản ánh, URL object, token hoặc đường tải riêng tư vào projection.

## Flow Mobile đã nối trong source

1. Crew mở nhiệm vụ → **Xem bản đồ và vị trí nguồn** khi chưa có điểm Defect; cũng có thể vào **Vị trí và lịch sử** → **Mở bản đồ**. Dòng vị trí ở chi tiết báo số điểm tham khảo khi có nguồn hợp lệ.
2. Reader lấy detail, geometry, history và detail kiểm lại; kiểm session/assignment/task ETag cùng `locationReferences.version`. Geometry 409 do chưa có segment-set không làm mất GPS nguồn hợp lệ.
3. Bản đồ hiển thị marker Defect nếu có và các marker nguồn với nhãn riêng. Khung nhìn gồm điểm nguồn để tránh marker nằm ngoài tuyến đang chọn.
4. Chọn một GPS nguồn; app hiện tọa độ/sai số và nút **Dẫn đường tới điểm tham khảo đã chọn**. Chỉ mở Google Maps sau thao tác chọn và bấm rõ ràng. Không cần quyền GPS điện thoại để hiển thị/đưa điểm đã lưu sang Maps; ứng dụng Maps có thể tự hỏi vị trí hiện tại cho tính năng dẫn đường của nó.
5. Server cũ chưa có field vẫn đọc được như trước. Không tự tạo điểm đích nếu thiếu cả geometry lẫn GPS nguồn.

## Guard, errors và giới hạn

- API giữ 401/403/404 hiện hành; đọc sai Crew, hết assignment hoặc mất membership không nhận nguồn vị trí.
- 409 `concurrency_conflict` khi task/source links/telemetry đổi trong lúc đọc. Mobile tải lại nguồn; không dùng nội dung vừa đọc như snapshot hiện hành.
- Response chi tiết Crew dùng `Cache-Control: no-store`; task ETag vẫn dành cho phiên bản task. Không dùng task ETag làm cache validator duy nhất của GPS tham khảo.
- Việc nhận GPS nguồn không thay `locationProof`, `GPS_SOURCE_BINDING_UNAVAILABLE`, FIELD readiness, signature, policy, quyền thi công hoặc điều kiện PM ACCEPT.
- Không sửa `Defects.Geometry`, trạng thái file VERIFIED hay dữ liệu production để làm GPS xuất hiện.
- Chưa nghiệm thu app Android/màn hình/Google Maps thực tế khi chưa có thiết bị; test Node là logic và handler mock. Phải phát hành BE và build Mobile chứa consumer trước khi người dùng dùng được trên production.

## Nguồn implementation

- BE: `FieldInspectionWorkflowRepository.cs` (`location-sources` nội bộ); `FieldInspectionWorkflowService.Location.cs`; `InspectionsFacts.cs`; `FieldInspectionWorkflowDtos.cs`; `AiVideoTelemetryService.ReadCandidateReferenceAsync` tái dùng proof/hash/byte verification hiện hành.
- Mobile: `crewSafetyWorkflow.ts`, `crew-map-geometry.ts`, `CrewTaskFacts.tsx`, `CrewTaskMap.tsx`, `CrewLocationReferences.tsx`.
- Acceptance: `H3FieldInspectionWorkflowHttpTests.Location.cs` (SQL/HTTP), `RealAiCandidateFactsReaderTests.CrewLocation.cs` (AI/storage mock), `ManualSwaggerContractTests`, `crew-location-references.test.cjs` và regression bản đồ hiện hành.

## Tình trạng tài liệu contract

GET task, schema `FieldTaskViewFact` và hai schema vị trí mới trong `openapi.json` được đồng bộ theo export runtime local; 409 `concurrency_conflict` đã được ghi vào catalog. Snapshot bàn giao vốn còn drift ở các route/schema ngoài task; lượt này giữ nguyên các phần đó, không coi toàn bộ snapshot lịch sử là bản export runtime hiện hành.

## Tin nhắn sẵn gửi Tùng — chỉ soạn, chưa gửi

Tùng ơi, BE đã bổ sung `locationReferences` vào GET `/api/v1/projects/{projectId}/field-inspection-tasks/{taskId}` cho Crew đúng phân công. Trước đây Web xem được GPS ảnh/Drone nhưng task chỉ trả `defectTarget` từ geometry nên Mobile thiếu điểm. Field mới trả danh sách GPS nguồn kèm provenance, sai số và version riêng. Giữ `defectTarget` là điểm Defect; GPS ảnh/Drone chỉ hiển thị tham khảo, không tự coi đã xác minh hoặc đủ điều kiện nghiệm thu. Khi nhiều điểm, để Crew chọn rõ điểm rồi dẫn đường; 409 `concurrency_conflict` thì đọc lại. Không cần quyền GPS điện thoại để vẽ tọa độ đã lưu.

Consumer Mobile đã sửa trong checkout local `D:\DO_AN\FE_Drone_Mobile`, chưa commit/push/build APK: chi tiết → bản đồ → chọn GPS nguồn → dẫn đường tham khảo. Typecheck và 2705 test Node đạt; Android thật chưa nghiệm thu. BE cũng chưa deploy Ubuntu trong task này, nên endpoint production chưa có field mới cho đến lượt phát hành riêng. Contract và ví dụ đầy đủ ở file này.
