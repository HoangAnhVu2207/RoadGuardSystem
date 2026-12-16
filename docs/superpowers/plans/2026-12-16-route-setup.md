# Kế hoạch triển khai R4 và B6 sau công bố hình học

**Trạng thái** Thực thi khi chủ sản phẩm duyệt triển khai. Xem [đặc tả và kết quả kiểm chứng](../../../planning/development/RC4-ROUTE-SETUP.md#kiểm-chứng-trước-phát-hành) và [hợp đồng bàn giao](../../handoff/2026-12-16-route-setup/README.md).

## Plan

Một dịch vụ dựng tuyến chuẩn hóa dùng chung cho xem trước, ghi và kiểm W32. Tách phép tính thuần khỏi SQL, lưu lựa chọn vị trí quay cùng W32. Không phụ thuộc thứ tự FE hoàn thành. Web mock theo spec, Mobile dùng API đọc snapshot đang có. Phạm vi kiểm tra là SQL Server cô lập, sau đó mới đến QA được cấp dữ liệu.

## Tasks · mỗi ô bắt đầu bằng test đỏ, sửa tối thiểu, chạy xanh rồi refactor

- [ ] **T1 — tái hiện.** Trong tests/RoadGuardSystem.ApiTests/Projects/CrewTaskRouteHttpTests.cs và Anh01GeometryWorkflowTests.cs tạo dự án bằng API, publish, kiểm tự ánh xạ khi đủ nguồn và chỉ yêu cầu PM chọn nếu mơ hồ. Với tuyến nhiều nhánh, viết ca PM gọi candidates và POST, kỳ vọng 201, GET trả đúng một mã và W39 đúng các version. Đầu tiên phải đỏ do chưa có endpoint. Bổ sung dự án cũ không cần publish lại và Sup/Crew/Operator không được ghi.
- [ ] **T2 — miền.** Thêm RoadGuardSystem.BusinessObjects/Projects/ProjectRouteBuilder.cs và unit tests. Kiểm đảo chiều, nhánh, khoảng hở, NaN, lặp đoạn, đầu cuối khác nhau, profile rộng đổi giữa đoạn, bảo hành, offset sau round. Ca 9.000 m có mốc 0/2600/3400/9000 rộng 3/4/5 m. So sánh tọa độ đã đảo và lý trình. Xác minh quy tắc rộng/bảo hành từ dữ liệu thực trước khi chốt schema.
- [ ] **T3 — lưu.** Thiết kế nâng cấp tăng thêm trong planning/development/RC4-ROUTE-SETUP.schema.sql sau B2/B6, đối chiếu SandboxSeedGuard, không sửa migration cũ. Bản ghi nguồn bất biến theo project, route, version, ordinal và ràng buộc FK, chiều, tập publish. Kiểm chạy hai lần, rollback giao dịch giữa chừng và DB có lịch sử. Repository Projects/ProjectRouteSetupRepository.cs và Inspections/CrewTaskRouteResolver.cs phải đọc cùng kết quả. Khóa theo thứ tự dự án, tuyến, đoạn, công việc. Hai yêu cầu đồng thời chỉ một lần ghi. Không suy phiên bản cũ từ dữ liệu mới.
- [ ] **T4 — API.** DTO trong RoadGuardSystem.DTOs/Projects, controller trong RoadGuardSystem.API/Controllers, đăng ký DI theo module hiện có. Kiểm scope, chống CSRF theo cơ chế Web, ETag, Idempotency-Key, cursor và envelope. Chạy lại CrewTaskRouteHttpTests và kiểm Swagger. Không thay ID cũ. Xác thực server-side không tin chiều dài/rộng do client truyền.
- [ ] **T5 — khoá nghiệp vụ.** Kiểm GeometryWorkflowPersistenceService, CrewTaskAssignmentHttpTests, ReporterRoutingMapHttpTests, B5NormalPlanDispatchHttpTests. Đua thay mapping với publish, W19, chuyển Crew, W32 và W31. Xác nhận snapshot giữ nguyên, cả hai chiều khảo sát và sửa không giao đồng thời, khóa NORMAL đến W31. Kiểm W37 nhiều tuyến ứng viên, điểm ở biên đúng 60 m và ngoài hai đầu.
- [ ] **T6 — B6.** Trong B6DroneMissionHttpTests và DroneMissionCommandTests dựng tuyến 4 km qua API, không seed dải/profile riêng. W32 phải nhận ba legId thuộc hai chặng. Kiểm DroneMissionPlan, DroneMissionRepository.Geometry.cs, DroneMissionRepository.cs và DroneMissionRepository.Coverage.cs. Phân biệt nhiệm vụ mới với bản cũ bằng phiên bản hợp đồng rõ ràng, giữ đọc snapshot cũ và clip bổ sung. Kiểm điểm lý trình và khả năng chạy DroneTrackProjector từ dữ liệu hiện có. Kiểm M16, M18, M19, trùng video, đổi clip riêng, đảo chiều, lệch làn, dữ liệu GPS thiếu, kiểm bề rộng và phân tích AI theo đúng clip. Dùng MP4 thật. Với tuyến 9 km quay giữa, giữ ba chặng và ba clip.
- [ ] **T7 — bàn giao.** Cập nhật Swagger, WEB/openapi.yaml, WEB/ui-flow.yaml, API-INDEX, kịch bản và docs. Mobile chỉ cập nhật nếu snapshot thay đổi. Kiểm operationId tồn tại duy nhất, JSON mẫu đúng schema, lưu riêng trạng thái mock, SQL, server. Hai nét mép mở dịch nửa bề rộng, nội suy chỉ khi vẽ. PM thấy lý do thiếu dữ liệu, không tự chọn route đầu tiên.
- [ ] **T8 — review và nghiệm thu.** Chạy build và dotnet test dự án unit, sau đó dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj với filter FullyQualifiedName~CrewTaskRoute|FullyQualifiedName~GeometryWorkflow|FullyQualifiedName~CrewTaskAssignment|FullyQualifiedName~ReporterRoutingMap|FullyQualifiedName~B5NormalPlanDispatch|FullyQualifiedName~B6DroneMission|FullyQualifiedName~B6DroneUpload (đặt filter trong dấu nháy). Kiểm số test thực chạy, log TRX và chạy regression. Dùng SQL cô lập với MinIO, không trỏ bộ test tới server chung. Hai lượt review quyền/tranh chấp và geometry/khả năng nâng cấp trước phát hành.

## Analyze

| Rủi ro | Cách phát hiện trước khi bàn giao |
|---|---|
| Có GET nhưng chưa có writer | Chạy xuyên suốt từ publish bằng API, không seed mapping |
| Mapping lỗi bị lọc thành danh sách trống | So sánh bản ghi hợp lệ, trạng thái schema và W39 trong cùng dự án |
| B2 giới hạn một hàng mỗi đoạn, B6 version ngắn hơn | Test nhiều khoảng rộng cùng đoạn, token 128/129, tính toàn vẹn FK |
| Nhiều tuyến chung đoạn lách khóa | Đua hai lệnh giao cùng đoạn và kiểm W37 còn đủ lựa chọn |
| Hình học thay đổi lúc FE giữ nháp | W32 từ chối phiên bản cũ, mission đã giao vẫn đọc được |
| Thiếu thiết bị hoặc dữ liệu QA | Kiểm đúng quyền, thiết bị ACTIVE, bằng chứng tham chiếu và MP4 có GPS đúng tuyến |

**Chuỗi kiểm FE** Crew có ít nhất một ảnh tham chiếu, M05 → M06 và M06Content đủ tệp, kiểm hash, receipt rồi M03 online. Operator W39/W40/W32 → M15/M16/M32/M17 → M25–M29 VERIFIED → M18 từng legId → M19. Reporter M11 → W07/W08 và ca khác W09 → M13/M12/M14 → W07, giữ reportId. Không coi 401, 202 hay health xanh là đã qua E2E.

**Mốc trước Implement** Chủ sản phẩm đã chốt PM chọn vị trí quay theo từng chặng trên nhiệm vụ và yêu cầu triển khai. Các ca local và kết quả phát hành được ghi ở đặc tả, tách khỏi kế hoạch kiểm thử ở trên.
