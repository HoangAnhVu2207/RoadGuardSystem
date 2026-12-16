# RoadGuard · Kịch bản QA cho PM, Supervisor, Crew, Operator và Reporter

Dùng sau gói Mobile `ROADGUARD-WEB-MOBILE-DOT-06-IMPLEMENT` và Web `4.1.0-fe-handoff.4+pm06`. Chạy theo nhóm tính năng đã bật trên build đích. Mọi dòng bên dưới là kịch bản cần chạy. Xem số ca BE đã chạy trong [kế hoạch PM11](../../superpowers/plans/2026-12-17-pm11-crew.md). Xem request, nguồn ETag và quyền ở [bàn giao Web](BAN-GIAO-WEB-PM-SUPERVISOR.md), [bàn giao Mobile PM11](MOBILE/API-INDEX.md), [Mobile R4/B6](../2026-12-16-route-setup/MOBILE/R4-B6.md) và [QA PM11 chi tiết](QA.md). Mock UI, HTTP/SQL, ứng dụng thiết bị và server là bốn môi trường ghi kết quả riêng.

## Chuẩn bị

- Có tài khoản QA cho Sup, hai PM để thử đồng thời, Crew A/B, Operator O và Reporter R1/R2. Mỗi tài khoản sử dụng thông tin thử do nhóm cấp riêng. Có dự án P được cấp quyền và Q dùng để kiểm cách ly; một tuyến 4 km còn bảo hành, một tuyến nhiều đoạn có bề rộng thay đổi, một nguồn đã publish chưa tạo tuyến R4, một tuyến bên ngoài phạm vi; một Drone có quyền sử dụng đã sẵn sàng. PM chỉ tạo dữ liệu trong P QA.
- D01–D05 VERIFIED cùng tuyến, nằm trên ít nhất hai đoạn. Thêm một lỗi OPEN, một CLOSED, một lỗi khác tuyến, một vùng vá, một đoạn hết bảo hành và dữ liệu chưa hoàn chỉnh. Có policy V1 cho đủ sáu mã, V2 để thử thay thế. Để riêng một dự án QA thiếu policy.
- R17 của R1 và R18 của R2 cùng báo lỗi A tại hai report khác nhau. R19 của R1 phản ánh lỗi B. Chuẩn bị một phản ánh thiếu GPS trong fixture, một tọa độ chính xác 60 m tới tim trong phạm vi hai đầu, một hơn 60 m và một nằm qua đầu hoặc cuối tuyến. Tạo tệp lỗi bằng fixture kiểm thử, không thay byte trong hồ sơ đang nghiệm thu.
- Thiết bị di động có camera/GPS/đăng ký khóa ký và điều khiển ngắt mạng. MP4 theo đường bay, có mẫu GPS hợp lệ, mẫu thiếu telemetry, mẫu GPS gián đoạn và mẫu khoảng quay sai. Mạng bị giới hạn băng thông hoặc đứt giữa multipart cần đánh dấu riêng. Dùng video cỡ gần 800 MB cho ca hiệu năng.
- Trước khi chạy, ghi BE commit/SQL, client build, base URL, vai trò, project/route UUID, đồng hồ UTC và gateway/storage. Xác nhận dữ liệu reset của riêng phiên QA, không reset DB chung. Ghi ID giao dịch, request đã bỏ thông tin nhạy cảm, mã HTTP, code, correlationId, ETag trước/sau và quan sát ở client vai trò kế tiếp. Nếu không thể tạo dữ liệu/thiết bị, ghi BLOCKED cùng điều kiện cụ thể.

## A. Đăng nhập, phạm vi và tải tệp

| Ca | Ai · bước chạy | Kỳ vọng |
|---|---|---|
| A01 | PM/Sup Web xin CSRF → login → xin CSRF phiên → đọc session → reload → renew → logout. Thử cookie hết hạn, CSRF thiếu/sai và tài khoản cần đổi mật khẩu. | Hành vi đúng nguồn session; lệnh ghi thiếu CSRF bị từ chối; logout xong phiên cũ hết quyền. Bản UI chỉ hiện quyền của session mới. |
| A02 | Cả năm vai trò dùng ID thật của P mở từ Q; dùng link ảnh từ Reporter khác, Crew khác, nhiệm vụ khác, hoặc đã logout; lần lượt gọi lệnh ghi bằng vai trò chỉ có quyền đọc. | HTTP 401/403/404 theo hợp đồng, không lộ ảnh, metadata, hồ sơ và thông tin người khác. |
| A03 | Hai tab dùng cùng ETag, ghi thành công tab 1, gửi tab 2 bằng thẻ cũ. Ngắt mạng sau server commit rồi thử lại với đúng khóa/thân gốc, sau đó tái dùng khóa cho body khác. | Xung đột yêu cầu đọc lại; phát lại hợp lệ cho cùng kết quả, không phát sinh record/thông báo thứ hai; body khác bị từ chối. |
| A04 | Reporter M20–M24 và Crew/Operator upload theo M25–M29. Ngắt mạng khi đang PUT, hết hạn URL, nhận lại phần còn thiếu, gửi complete lặp và cố đăng ký nghiệp vụ khi object đang VERIFYING. | Tải tiếp phần thiếu, giữ thứ tự và hash/ETag parts, chờ file dùng được. Đổi mạng hoặc khởi động app không bắt đầu lại cả file khi có thể tiếp tục. |
| A05 | Crew chụp nhiều bộ 3–5 ảnh trên máy thật và đồng bộ ở mạng yếu. Thử định dạng/loại file sai, hash không trùng, tệp/người tải khác; Operator dùng MP4 800 MB. | BE loại tệp sai. Ghi p50/p95 thời gian chụp/lưu, phản hồi API mở phiên, byte gửi lại và thời gian xác minh. Ghi kết quả đo thực tế, thời gian phụ thuộc băng thông. Gửi ảnh nhỏ trước khi có nhiều upload song song phù hợp. |

## B. Dự án, hình học, danh mục và chính sách

| Ca | Ai · bước chạy | Kỳ vọng |
|---|---|---|
| B01 | Sup/PM kiểm chuẩn bị dự án P và vai trò, PM chọn thành viên, Sup mở lịch sử theo quyền. Từ thành viên dùng userId vào W17 và so W40. | Thành viên, thông tin liên hệ, ứng viên thêm vào dự án và ứng viên giao việc dùng đúng nguồn; không nối bằng tên; outside-scope bị loại. |
| B02 | PM lập draft hình học có hệ tọa độ, xem preview, gửi Sup; Sup thử trả với lý do rồi duyệt bản trình sửa; PM publish segment set. | Draft/readiness chỉ ra trường thiếu; đúng phiên bản mới được công bố; dùng lại đúng ETag; Work package, geometry package và nguồn phân đoạn hiển thị đúng. |
| B03 | Nguồn mới liên tục, nguồn cũ đã publish và nguồn có nhánh. Sau publish gọi ListProjectRoutes; nếu rỗng đi qua candidates, CreateProjectRoute và W39. | Tuyến tự tạo khi đủ điều kiện; PM chọn thứ tự/chiều ở tuyến cần lập; endpoint trả routeId thật. Không dùng ID phiên bản đoạn cho W39/W40. |
| B04 | PM thay tuyến với W39 ETag, thử ID đoạn thuộc Q, segment set cũ và tuyến không nối. Sau khi dữ liệu nguồn đổi, mở lại W39 rồi thử W20/W32. | Bảo toàn routeId khi PUT hợp lệ, geometryVersion/ETag hiện hành. Chỉ đúng dòng khi input sai; không giao với nguồn cũ; giữ nháp Web. |
| B05 | PM và Sup đọc W01, thử lệnh ghi catalog. PM W03/W05 với 5/6 mã và với đủ 6 mã. Chọn từng loại nhiệm vụ khi P thiếu chính sách. | Chỉ đọc bộ danh mục cố định. 403 khi ghi catalog. Policy thiếu bị chặn và Web dẫn tới thiết lập; tạo hợp lệ sau phát hành. |
| B06 | Giao V1, phát hành V2 theo quyền BE rồi giao lần kế tiếp ở tuyến rảnh. Mở W06 cho nhiệm vụ cũ, kiểm bundle cả hai. | Nhiệm vụ cũ dùng V1, nhiệm vụ mới ghim V2. Nếu BE báo khóa theo trạng thái môi trường, ghi code và không lách bằng lệnh khác. |
| B07 | Chạy các list W17/W22/W14/W37/W24/W38/W12 có ít nhất 5 dòng, limit=2; có ba mốc trùng, một dòng thiếu hạn và ID ngoài quyền. Cuộn hết, đổi filter rồi tái dùng cursor cũ. | Thứ tự theo hợp đồng từng list. Tập tĩnh không lặp/mất ID; filter mới khởi động lại từ đầu; ID Q không xuất hiện. |

## C. Reporter và xác minh hiện trường

| Ca | Ai · bước chạy | Kỳ vọng |
|---|---|---|
| C01 | Reporter dùng M20–M24 → M11 gửi một lỗi với nhiều ảnh chụp tại chỗ. Bấm “Thêm lỗi phản ánh” để gửi lỗi thứ hai; mở M12/M13. | Một report cho mỗi lỗi, tọa độ ảnh đầu là vị trí lỗi; ảnh còn lại là bổ sung. Mỗi report có ID riêng và mới gửi hiện Đang xử lý. |
| C02 | Sup mở W36/W07/W41, thử đúng 60 m, vượt 60 m, thiếu GPS hoặc ngoài hai đầu; thử route bằng phiên cũ sau khi nguồn đổi. | Chỉ phương án đúng phạm vi mới chuyển được. UI cho chọn lại dự án hoặc W09. 412/đọc lại khi phiên bản đổi. Reporter thấy Đã tiếp nhận sau điều phối hợp lệ. |
| C03 | Sup tạo W09 với lý do rõ. Reporter nhận thông báo, chụp bổ sung tại chỗ, M14 đúng ETag, Sup đọc lại W36/W07/W41. Thử reporter khác gửi vào ID. | Cùng report và Case; giữ bằng chứng/lịch sử trước; vị trí đánh giá lại và phân quyền file đúng. |
| C04 | PM đọc W37 có nhiều candidateRouteIds, dùng W39 đối chiếu đoạn, tự chọn tuyến; tạo W19 FIELD. Crew nộp điểm cùng assignment, report, point; thêm một điểm NO_DEFECT. | Nguồn tự về đúng Report/điểm. Gửi nhầm reportId hoặc routeId bị chặn. PM mở W10 nhóm theo Report và thấy điểm nào còn thiếu. |
| C05 | PM gắn D-A có sẵn hoặc tạo D-B từ thẻ W10 qua W14/W15, tải lại rồi W11 khi đủ. Kiểm gộp/tách trong build có tính năng, đọc lại W10/W46. | Một lần chốt Case, không tạo trùng do nhiều ảnh. Scope và các nhóm khôi phục đúng sau gộp/tách. ETag W10 cho W11, W46 cho W45 legacy. |
| C06 | Chuẩn bị hồ sơ bị từ chối theo thao tác đã có ở build QA. Reporter mở M13 cho các report còn lại và kiểm màn ảnh. | Bị từ chối chỉ trên report tương ứng, không tự hiển thị ảnh hoàn công. Kiểm trạng thái ngoài bốn nhãn đã chốt không xuất hiện trên UI. |

## D. Điều phối Crew, GPS và bằng chứng

| Ca | Ai · bước chạy | Kỳ vọng |
|---|---|---|
| D01 | PM W14 → W19 với 5 lỗi cùng tuyến/2 đoạn → W18/W02/W40 → W20. Thử ID trùng, khác tuyến, OPEN, CLOSED, REPAIR_PATCH, GPS thiếu và đoạn hết hạn. | Chỉ dòng đủ điều kiện được giữ. Một task, một Crew, đúng tập lỗi. Từng lỗi sai được chỉ ra qua issue/metadata trên PM11. |
| D02 | Đổi trạng thái D02 và vị trí D04 giữa W19/W20. Lần lượt đổi policy, hết hạn nháp, đổi Crew, sửa hình học, thử W20 từ hai PM đồng thời. | 409 có section/field/defectId đúng tình huống. DRAFT và lựa chọn còn nguyên khi thất bại. Một lần giao giữ tuyến; không có offer/pin/thông báo nửa chừng. |
| D03 | Thử khi tuyến đang SURVEY/MEASURE/FIELD giao NORMAL và khi NORMAL đang mở giao chuyến khác. Giao trên tuyến thứ hai độc lập. Thử task quá hạn. | Không giao trùng cả hai chiều. Chặn tuyến đang giữ kèm đối tượng đang giữ nếu có quyền. Trễ chưa giải phóng tuyến. |
| D04 | Crew A mở M05, tải một phần M06 rồi thử M03. Tải đủ nhưng đổi hash: thử lại. Giữ đúng byte, receipt và hash, M03 online; tắt mạng trước nút M03 trên lần phân công khác. | BE từ chối chuẩn bị thiếu hoặc sai. Chỉ nhận có mạng và đã tải đủ. Sau nhận giải mã đúng, kiểm hash nội dung, làm offline được. |
| D05 | PM đổi A đang chờ hoặc A đã từ chối sang B bằng popup. Hủy popup lần 1, xác nhận lần 2. Thử đổi lần hai, đổi sau A nhận và gửi M03/M07 bằng nguồn A sau khi đã chuyển. | Trên B chỉ có Nhận. Hủy không gửi; ghi đúng 1/1; khóa đổi khi đã nhận; BE từ chối nguồn cũ, giữ bằng chứng của người được giao mới. |
| D06 | Crew thực hiện offline, nộp sau hạn. Kiểm Web trước và sau sync; thử quyền gia hạn trước nhận bằng W42. | Vẫn nhận dữ liệu đúng, có cảnh báo/hành vi UI theo thời điểm trước và sau nộp. Lịch sử giữ thời hạn cũ/mới; sau hết hạn vẫn giữ khóa tới mốc hoàn tất của nhiệm vụ. |
| D07 | Crew chạy SURVEY rỗng và chạy SURVEY có lỗi mới. Thử lỗi mới có GPS ở biên 60 m tim tuyến và ngoài hai đầu, GPS accuracy 60 m và 60 m + 1; thử từ thư viện ảnh. | 0 lỗi hoàn tất với zeroFindings. Camera dùng tọa độ tươi, từ chối bộ ảnh không tại hiện trường. Lỗi mới chỉ ghi/sửa theo phạm vi và quyền. |
| D08 | NORMAL trên thiết bị: xem vòng 60 m và ảnh gốc, chụp 2/3/5/6 ảnh trước, chốt, thử đổi ảnh trước và mở camera sau. Chụp sau với khoảng lệch ≤60, 60–120, >120 và accuracy >60. | Tối thiểu 3, tối đa 5 mỗi bộ. Trước chốt không mở bước sau; chốt xong không đổi bộ trước. Camera và kiểm nộp/phạm vi tách theo hợp đồng. Ảnh lệch trên 60 m tới 120 m vẫn gắn defectId gốc và có cảnh báo theo file. Trên 120 m trả `normal_photo_outside`, accuracy >60 m không hợp lệ. Camera vẫn có thể mở để Crew đối chiếu vị trí và chụp lại. Lỗi mới ngoài 60 m có ID riêng nếu vẫn trong tuyến bảo hành. |
| D09 | Crew đo ổ gà 500×300×50 mm, thử thiếu sâu, dài < rộng, giá trị âm và volume lệch. Thử nứt xiên, da cá sấu, vết vá và 4/5 dòng hợp lệ. | Thể tích tính ra 0,007500000 m³ và không có ô nhập bắt buộc. Nứt xiên/da cá sấu theo bộ quy tắc ghim, đi NORMAL. Giữ 4/5 khi một lỗi sai, M09 báo thiếu, gửi lại đúng một dòng. |
| D10 | Đồng bộ ảnh theo nguồn ký → M31 → M30 → M26–M29 → M07. Rút mạng khi sync, phục hồi phiên, thử duplicate batchId, ID ảnh sai, hash sai, capture sai vòng. | Receipt ACCEPTED/RETRY/REJECTED theo dòng, tải lại M08 trước khi retry. Dùng đúng snapshot/phân công, bảo toàn phần đã nhận và hồ sơ cũ. |
| D11 | Fast Track đủ chính sách, đo đạt các ngưỡng và checklist, chụp 3–5 ảnh trước/sau. Lấy mốc ảnh cuối bộ trước/sau ký; mô phỏng quá 24h trong hạn và ngoài thời hạn/hiệu lực. | Cho phép trong khoảng hiệu lực đã ghim, không áp trần 24h. Thời gian dựa mốc đã ký, cảnh báo/luồng hết hạn đúng dữ liệu. PM hậu kiểm qua W22/W23, không tạo task Fast Track riêng. |

## E. Sự cố PM11 và nghiệm thu sửa chữa

| Ca | Ai · bước chạy | Kỳ vọng |
|---|---|---|
| E01 | D03 đã sửa thật, ảnh BEFORE mất vĩnh viễn nhưng còn khóa đã ký. M28/M29 xác nhận không có bản usable. Thử báo sự cố khi còn file tốt, đang VERIFYING, hoặc dùng fileId không khớp. | Ca còn phục hồi tiếp tục retry đúng nguồn. BE từ chối mở sự cố giả; phiên còn xác minh chờ kết quả trước. |
| E02 | Với D03 thật sự mất file, khai báo nguồn ký, giữ ID BE, hủy upload BEFORE khi được phép, M07 để lấy CHECK_BEFORE_SOURCE → report incident. PM W18 → yêu cầu xác minh. Crew chụp 3–5 ảnh CURRENT_CONDITION sau requestedAt và nộp đúng attempt. | Cùng một Crew/phân công và nguồn, có OPEN → VERIFY_REQUIRED → REVIEW_REQUIRED. Ảnh hiện trạng đúng GPS, có thể mở bằng phiên PM. Chưa đủ kết quả hoặc còn sự cố mở thì chưa hoàn tất task. |
| E03 | PM kết luận lần lượt NEEDS_NORMAL và CONDITION_REPAIRED trên hai fixture. Thử thiếu khóa BEFORE, nộp lệch >60 m, ảnh 2/6, attempt cũ, sai Crew và phát lại kết luận. | NEEDS_NORMAL giữ hoặc tạo đúng một defect theo nguồn hiện hành. CONDITION_REPAIRED lưu nội bộ, không tạo m³ hoặc ảnh công khai. Thiếu căn cứ giữ trạng thái điều tra. |
| E04 | PM W25 trình 3 lỗi NORMAL rồi Sup W27 trả 1 dòng. PM trình lại toàn bộ với previousRevisionId. Sup duyệt, PM thử W43 trước giao và W28 trên phiên bản được duyệt khác. | Trả hoặc rút cả đợt, lịch sử các bản nguyên vẹn. Giao đúng bản APPROVED, một task chứa tất cả các dòng. |
| E05 | Crew nộp NORMAL đã duyệt không nhập lại số đo. Thử riêng lỗi mới thiếu số đo trên cùng chuyến, kiểm lỗi theo trường. Nộp 2/3 dòng rồi gọi M10. Khi đủ mới PM W30 với 1 ACCEPT, 1 REWORK, 1 VERIFY_AGAIN. Thử làm lại sau hết bảo hành. | Chưa đủ vòng thì không duyệt; giữ dòng đạt, tạo vòng cho đúng hai dòng, dùng lại Crew. VERIFY_AGAIN ảnh hiện trạng, REWORK thực hiện sửa. Có thể nộp sau hết bảo hành nếu gói gốc giao hợp lệ. |
| E06 | Sup gọi W31 sớm hoặc với round/ETag cũ, rồi gọi đúng sau PM duyệt đủ. Kiểm Reporter, ảnh sau và W17 trước/sau. | Chỉ xác nhận cuối thành công mới đóng gói, tự công bố ảnh sau cho Report có liên quan và thả khóa NORMAL. |
| E07 | PM W23 ACCEPT A rồi trình W25 với items rỗng và fastTrackResultIds của A. Sup dùng ETag W26 gọi W31. R1/R2 cùng kiểm R17/R18 và R19 trước/sau. | Chưa W31 thì A chưa công khai. Đợt chỉ Fast Track không có chuyến Crew mới. R17/R18 chỉ có ảnh A. R19 chờ đến khi Sup nghiệm thu B. |
| E08 | PM thử W45 với recipient hoặc bằng chứng sai, ETag W46 cũ, summary quá 1.000; thử chỉ nút W31 khi đi đúng luồng. Gắn nguồn vào lỗi CLOSED và liên kết lỗi tái phát qua W44. | BE chặn sai phạm vi. W31 đủ cho luồng hiện hành. Lỗi mới có mã mới, W44 lưu lịch sử về lỗi và gói trước đó. |

## F. Drone, AI, heatmap và báo cáo

| Ca | Ai · bước chạy | Kỳ vọng |
|---|---|---|
| F01 | Chọn tuyến 4 km ở W39, lập 0–3 km với Làn trái và Làn phải, 3–4 km với Giữa đường. Thử ba legId thật bằng W32. Kiểm tuyến 9 km rộng 3/4/5 m và giao 3×3 km. | Web/Mobile vẽ hai nét mở, chặng có thể qua mốc đổi rộng, khoảng và bề rộng đúng. Tuyến 4 km có hai chặng/ba ô clip, tuyến 9 km một vị trí mỗi chặng có ba ô. |
| F02 | W32 với khoảng trống/chồng bất hợp lệ, chặng >3.000, mã vị trí lặp, hình học cũ, thiếu quy chiếu, operator khác dự án. | Mỗi lỗi chặn giao, Web giữ nháp. Không có chuyến/leg thừa. |
| F03 | M15/M16 → M32 Drone đủ điều kiện → M17 nhận. Đổi Drone không đủ điều kiện, thử bằng Operator khác, kiểm route snapshot và dẫn tới đầu chặng. | Chỉ Operator được giao và Drone hợp lệ nhận được. FE giữ hình học snapshot, làm nổi hai mép đúng khoảng đang chọn. |
| F04 | Thử tệp ngoài MP4, MP4 thiếu GPS, clip hợp lệ; upload từ máy và M18 vào từng leg, thử gắn sai leg hoặc sai replacesClipId. M19/W33 đọc phủ chặng. | Chỉ MP4 được nhận ở đầu vào; telemetry/SRT do hệ thống trích khi hỗ trợ. Tệp thiếu GPS có lý do cụ thể. Một clip hiện hành mỗi leg, không cộng phủ qua clip cũ. |
| F05 | PM W34 bổ sung leg lỗi, lý do trống, 1.000/1.001 ký tự; Operator nộp clip thay hoặc chặng con. Thử confirmDroneStrips bằng reviewId/ETag cũ. | Giữ các leg đã đạt. Operator dùng đúng leg và phiên bản clip hiện hành; giới hạn nhập đúng; xác nhận chỉ với danh sách review hiện hành. |
| F06 | Sau clip hợp lệ, đọc W12, thử nguồn chưa sẵn rồi nguồn có ảnh. PM W13 CONFIRM/LINK/DISMISS; chạy W14/W16 sau mỗi thao tác. | Không duyệt nhầm mission/ảnh. Khi W12 thiếu mốc frame, chỉ hiển thị dữ liệu có thật. Heatmap đếm defectId đã xác nhận, không đếm theo ảnh/người báo/vùng vá tốt. |
| F07 | Web kiểm overview theo từng dự án, reports/summary/items/timeline và notifications từ Sup/PM. Dùng khoảng không có dữ liệu và dự án ngoài quyền. Thử export nếu đã bật trên build. | Trạng thái thiếu dữ liệu có nhãn. Timeline mở đúng aggregate. Export chờ trạng thái sẵn sàng trước khi tải, báo lỗi nếu không hoàn thành, không giữ loading vô hạn. |

## Mẫu ghi kết quả

| ID | Build BE / Client / Môi trường | Vai trò và ID dữ liệu | Thực tế / HTTP / code / correlationId | PASS / FAIL / BLOCKED |
|---|---|---|---|---|
| Ví dụ D02 | điền khi chạy | taskId, D02 và D04 | lưu ID sai đúng dòng, ETag trước/sau và kiểm W18 | ☐ |

Ca phát hành ưu tiên A01–A04, B02–B06, C01–C05, D01–D11, E01–E08 và F01–F06. Khi QA chưa có PM11 trên BE/SQL, các ca E01–E03 và lỗi có `issues[]` chạy mock trước rồi lập lịch retest HTTP và thiết bị. Giữ tệp lỗi, clip đo hiệu năng và log tối giản trong phạm vi chia sẻ QA.
