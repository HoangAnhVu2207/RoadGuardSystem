# Kịch bản tích hợp PM11

## Chuẩn bị

Dùng một dự án QA riêng có chính sách đủ sáu mã, tuyến R4 đã công bố và hai đoạn còn bảo hành, một tuyến khác, PM, Supervisor, Crew A, Crew B, cùng thiết bị Android đã đăng ký cho mỗi Crew. Chuẩn bị một nhiệm vụ đã giao từ build cũ và một bản nháp cũ có thể bỏ. Tách các ca cần giữ khóa tuyến sang các tuyến hoặc dự án khác. Dùng ảnh thực ở thiết bị cho bước nghiệm thu camera, GPS, mất mạng và ký. Với mock, UUID là dữ liệu fixture. Với API thật, lấy ID và token qua các response; giữ bản ghi đã ẩn thông tin cá nhân, `correlationId`, ETag, biên nhận và trạng thái W18/M08.

## Web và nhận nhiệm vụ

| Ca | Thao tác | Kỳ vọng |
| --- | --- | --- |
| W01 | W14 lọc tuyến gồm 5 lỗi VERIFIED trên hai đoạn, thêm dòng OPEN, RESOLVED, CLOSED, REPAIR_PATCH và một đoạn hết bảo hành | Tách dòng được chọn với lịch sử. Hiện nguyên nhân ngay trên dòng hoặc trong chi tiết. |
| W02 | Chọn 5 lỗi hợp lệ và W19 tạo MEASURE | Một nháp, một tuyến, đúng năm mã. PM chọn một Crew khi giao. |
| W03 | W19 gửi ID trùng, khác tuyến, ngoài dự án hoặc thay trạng thái trong lúc chọn | Hiện đúng dòng có lỗi. Mã ngoài quyền chỉ có lý do tổng quát. |
| W04 | Sau W19 đổi D02 sang RESOLVED và dời D04, gọi W20 | `409 task_scope_changed`, đúng vị trí cả hai issue. Nháp còn, không giữ tuyến/ghim chính sách/giao Crew một phần. |
| W05 | Thử đổi loại, severity, tập ảnh, phiên bản đoạn. Sau đó chỉ đổi thứ tự ảnh | Mỗi trường thay đổi chỉ rõ tại dòng. Thay thứ tự danh sách ảnh không làm đổi tập ảnh. |
| W06 | Giao một nháp MEASURE cũ thiếu dấu scope | Yêu cầu lập lại nháp. Nháp vẫn đọc được và các phân công cũ vẫn có thể đồng bộ. |
| W07 | Từng lần thiếu chính sách, tuyến sai phiên bản, tuyến đang bị giữ, Crew không hợp lệ, If-Match cũ | Web biết đúng cụm cần sửa. Khi tải lại ETag, PM xem thay đổi trước khi gửi lại. |
| W08 | Hai PM cùng giao gói hoặc cho hai tuyến chung đoạn. Mất phản hồi sau giao rồi phát lại cùng khóa | Một bên giữ tuyến. Retry cùng yêu cầu lấy đúng biên nhận. |
| W09 | M05 có ảnh tham chiếu. Tắt mạng giữa M06, sau đó đưa lại mạng | M03 chỉ mở khi cả gói sẵn sàng. Chỉ online mới nhận được. Sau M03 có thể đi offline. |
| W10 | A chưa nhận hoặc đã từ chối. PM xác nhận đã gọi và chuyển B. Thử chuyển lần hai, A sync, B nhận đúng bản | Chỉ một lần chuyển. B chỉ có Nhận. Nguồn mới từ A bị từ chối. |
| W11 | Crew đã nhận hoặc gói đã nộp, PM thử đổi Crew | Chặn đổi. Web hiển thị trạng thái công việc thực tế. |
| W12 | Lỗi có kết quả hiện trường chờ PM duyệt, thử giao đo lại trực tiếp từ kho | Thấy lý do đang chờ duyệt. Yêu cầu xác minh lại theo luồng PM đã có. |

## Số đo, ảnh và tiến độ

| Ca | Thao tác | Kỳ vọng |
| --- | --- | --- |
| M01 | Đo ổ gà 500 × 300 × 50 mm | Mobile tự tính 0,0075 m³. Với wire, dùng `"0.0075"` nếu gửi `volumeM3`. Cơ sở tính từ ba cạnh. |
| M02 | Bỏ độ sâu, nhập 0/âm, dài nhỏ hơn rộng, điền thể tích lệch | M07 từ chối từng dòng, chỉ đúng trường. Dòng đúng trong cùng lô được chấp nhận. |
| M03 | Nứt dọc/ngang/xiên gửi `lengthM`, `maxOpeningMm`; da cá sấu gửi `areaM2`; vết vá chỉ ghi nhận | Đúng dạng chuỗi thập phân dương cho các số đo này. Nứt xiên và da cá sấu chờ NORMAL. Vết vá chỉ quan sát. |
| M04 | Gửi số JSON ở trường decimal string, gửi type khác lỗi đã giao hoặc gửi thể tích cho nứt | Từ chối với field cụ thể. Sửa payload và gửi lô mới, giữ danh tính bản ghi nếu chưa được nhận. |
| M05 | OBSERVATION vượt một trong bốn ngưỡng ổ gà. Thử FAST_TRACK với trường hợp vượt và hồ sơ đạt đủ | OBSERVATION lưu, hồ sơ sửa nhanh chỉ được nhận khi đủ chính sách, GPS, ảnh và thời điểm. |
| M06 | Chụp 2/3/5/6 ảnh. Khóa bộ trước rồi thử sửa, xóa hoặc mở camera sau khi chưa đủ 3 | Bộ 3–5 ảnh qua kiểm. Mobile chỉ mở ảnh sau khi khóa bộ trước và không sửa bộ trước đã khóa. |
| M07 | Chụp trước/sau offline, kiểm ảnh cuối của mỗi bộ; sync lô 5 lỗi với D03 thiếu số đo | Mốc thao tác Fast Track khớp nguồn đã ký. M08 và W18 chỉ còn D03, M09 bị chặn. |
| M08 | Sửa D03 rồi gửi lại. Phát lại lô đúng khóa và hoàn tất | Đủ 5/5, một lần hiệu lực. PM không cần duyệt các dòng thường trước khi Crew chốt M09. |
| M09 | Chuyến khảo sát trống; phát hiện mới ở 59,99/60/>60 m từ tim và quá đầu/cuối tuyến | M09 cho chốt khảo sát 0 lỗi. Mobile và BE chỉ nhận phát hiện mới đủ điều kiện vị trí của tuyến. |
| M10 | Chờ hết hạn rồi đồng bộ bản hợp lệ; thử nhiệm vụ đã giao trước thay chính sách | Nhận dữ liệu, có dấu trễ trong lịch sử. Chính sách của nhiệm vụ vẫn theo bản ghim khi giao. |

## Sự cố và hồi quy nghiệm thu

| Ca | Thao tác | Kỳ vọng |
| --- | --- | --- |
| I01 | Mất phản hồi M07, ảnh đang kiểm checksum, URL PUT hết hạn hoặc mất mạng | Phát lại đúng yêu cầu hoặc tiếp tục upload ảnh gốc. Không mở sự cố cho lỗi tạm thời. |
| I02 | Giữ đủ nguồn v3 và chữ ký khóa trước, mất tệp vĩnh viễn trước khi PUT. Cấp fileId thật qua admission/upload, hủy đúng phiên không thể khôi phục, gửi M07 | Dòng FAST_TRACK bị từ chối ở bộ BEFORE, có `CHECK_BEFORE_SOURCE`. Không tự đổi thành OBSERVATION. |
| I03 | BEFORE tốt, lỗi chỉ ở AFTER hoặc GPS. Thử gửi sai `fileId` của cả bộ BEFORE vẫn còn khả dụng, rồi thử báo sự cố. Thử batch, nguồn và chữ ký giả. | Lỗi ánh xạ có thể trả `CHECK_BEFORE_SOURCE`, nhưng BE từ chối mở sự cố bằng `422 incident_source_unavailable` khi vẫn đủ bản gốc hoặc phiên còn dùng được. Kiểm lại ID và phục hồi bộ gốc. Chữ ký hoặc nguồn sai bị từ chối. |
| I04 | Báo sự cố hợp lệ. PM yêu cầu xác minh từ W18. Crew cùng phân công chụp 3–5 ảnh mới sau `requestedAt` | Một incident, thẻ `VERIFY_REQUIRED`, ảnh mới có scope `CURRENT_CONDITION`. M09/M10 còn khóa. |
| I05 | Ảnh hiện trạng 2/3/5/6 ảnh; GPS accuracy hoặc khoảng cách trên 60 m; mục đích sai; ảnh trước giờ; gửi bằng lượt cũ hoặc thiết bị khác | Chỉ nộp đủ ảnh mới trong lượt hợp lệ. Hiển thị nguyên nhân và tránh đổi lịch sử lượt cũ. |
| I06 | PM cần chụp lại, tạo attempt mới; thử ETag cũ, role sai, ticket từ dự án khác | Giữ ảnh của lượt cũ trong lịch sử PM. Chặn hành động sai phiên bản hoặc sai quyền. |
| I07 | Dùng hồ sơ gốc phục hồi đúng bộ khóa; thử đổi ID lỗi, mục tiêu hoặc bộ BEFORE; thử kết luận và phục hồi đồng thời | Một hiệu lực. Bản nguyên gốc được phục hồi chuyển incident sang `RECOVERED`. Bản đổi danh tính hoặc bộ ảnh không được dùng thay. |
| I08 | PM kết luận `CONDITION_REPAIRED` hai lần cùng khóa, sau đó thử khóa mới; Crew M08/M09 | Replay trả cùng kết quả. Chỉ một biên nhận ngoại lệ. Tuyến mở khi chuyến đầy đủ. Không ghi m³ Fast Track hoặc ảnh công khai từ sự cố. |
| I09 | PM kết luận `NEEDS_NORMAL` cho lỗi đã có và lỗi mới; vào kho sau khi chuyến chốt | Giữ mã lỗi đã có. Lỗi mới cần severity khi tạo dòng NORMAL. Giữ liên kết nội bộ đến bằng chứng hiện trạng. |
| I10 | Case có nhiều phản ánh, kết luận ngoại lệ cho đúng một FIELD point; thử tải ảnh bằng Reporter hoặc URL tập tin chung | W10 của PM trỏ đúng điểm. Ảnh nội bộ chỉ xem theo quyền PM, Reporter không có ảnh từ sự cố. |
| I11 | Gói NORMAL đang làm có phát hiện mới Fast Track gặp sự cố. Nộp chưa đủ kết quả NORMAL, rồi nộp đủ | M10 dùng `requiredResultIds` cho các dòng bắt buộc, không thay bằng biên nhận ngoại lệ. Khóa tuyến giữ tới W31. |
| I12 | Supervisor trả cả đợt NORMAL, Crew làm lại, hoặc PM trình đợt chỉ Fast Track đã duyệt | Giữ quy tắc W31. Reporter xem ảnh sau sửa theo công bố hợp lệ sau xác nhận đợt. Ngoại lệ chỉ có kết luận nội bộ không làm đổi trạng thái công khai. |
| I13 | Giữ nguồn GPS đã ký nhưng mất dấu khóa, thử xác minh và kết luận; thử thêm ảnh sau khi chuyến kết thúc | Có thể điều tra dựa trên nguồn xác thực. Thiếu căn cứ khóa thì không kết luận, không thêm ảnh sau đóng chuyến. |

### Khi giao QA

Đánh dấu từng dòng `MOCK`, `API`, `DEVICE` hoặc `BLOCKED`. Với `DEVICE`, ghi hệ điều hành, trạng thái mạng, thời gian chụp và thời gian sync, số ảnh mỗi bộ, kết quả GPS cùng mã task/incident đã ẩn dữ liệu nhận diện. Dùng tài khoản QA, không lấy ảnh hoặc GPS của phản ánh thật cho báo cáo.
