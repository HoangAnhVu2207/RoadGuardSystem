# Biên bản local · DJI_0162 · 03/12/2026

Phép đo phục vụ quyết định lấy mẫu FT95 và chọn bản phát cho FE. [Đặc tả và điều kiện bàn giao](VIDEO-REVIEW-DJI0162.md)

## Mẫu và môi trường

| Thành phần | Giá trị |
| --- | --- |
| BE | Nhánh `anh`, base develop `4cacd1e4d132de60cdb05d518e66948a2f08d8f6` |
| AI gitlink / runner | `308f0dcb4e7e77aa17b1b09f911c72c48350f6e3` / SHA-256 của mã runner `6971adda3311ac2e14d3e35d9c25c6df3055a298644109096670a04e1d0bb8e8` |
| AI image trên máy đo | `sha256:a78d1aa800e159fa2a92204d9ef7b8570faeedfae41a85ea7d877195aa4f5589` |
| Checkpoint FT95 | `bc14e1f0378310640d0e04583982ebb377475211d6d42837f2db494e32ed95a0` |
| Video nguồn | DJI_0162.MP4, 837.890.547 byte, SHA-256 `1f114b3fa94962ced96ded8e8942d88b5ce85aa5206da5e2b0962d6bdbef5a60` |
| Máy đo | i5-12500H, Docker Desktop Linux, worker giới hạn 2 CPU và 3 GiB. PyTorch CPU, OMP/MKL 2 luồng. |

## Cách đo và lặp lại

1. Mount cùng video read-only, kiểm checksum, dùng cùng image và model cho cả hai lượt. Dùng store riêng của worker, đăng ký một attempt, đánh dấu input đã verified, gọi worker thật một lần. Dùng `sampleFps` 3 hoặc 5 và `maxFrames=1000`. Lưu riêng timestamp, class, confidence và bbox của từng detection.
2. Đo từ lúc gọi `run_once` đến khi worker ghi kết quả. Thời gian trong `model.infer` gồm cả xử lý ảnh trong hàm. RSS là đỉnh của tiến trình Python chính. Hai phép đo này có phạm vi hẹp hơn tổng bộ nhớ container hoặc thời gian Operator nộp đến lúc PM mở kết quả.
3. Trích SRT nguồn tìm thấy 192 cue có GPS. Khi tạo input trong thử nghiệm ban đầu, metadata 192.000 ms lấy từ công cụ trên Windows làm worker trả `INPUT_METADATA_MISMATCH`. FFprobe Linux trong image đọc 191,566375 giây. Các lượt thành công dùng thời lượng do chính công cụ Linux đọc. Khi tích hợp, gửi video qua admission thật của BE để kiểm sự thống nhất giữa hai container.
4. Encode duy nhất một MP4 xem trước từ nguồn. FFmpeg dùng libx264 veryfast, 720p, yuv420p, bitrate mục tiêu 720 kbit/s, maxrate và bufsize 850k, keyframe khoảng 2 giây, `-map 0:v:0 -an -movflags +faststart`. Kiểm stream, frame count và thứ tự atom bằng ffprobe và bộ đọc ISO BMFF.
5. Phát qua HTTP Range trên loopback, Edge Chromium và cache lạnh. Giới hạn tải xuống bằng CDP ở 1,05 và 1,93 Mbps, độ trễ đặt 40 ms. Mỗi tệp chạy một lần ở mỗi tốc độ. Đợi tối đa 15 giây đến `playing`, đo tiếp 5 giây rồi tua đến giây 129 với hạn 12 giây. Đây là đường truyền mô phỏng trên desktop.

## Phạm vi kiểm thử BE

Phép đo ban đầu đạt 53/53 unit và 18/18 API với bộ lọc. Lần chạy unit đầu có 9 lỗi khi vùng tạm còn dưới 30 GiB. Chạy lại trên ổ E đủ dung lượng giữ nguyên kiểm tra tài nguyên và đạt cả 53. Bản tích hợp sau đó chạy Operator → SQL/MinIO → PM và kiểm hai API đọc mới. [Kết quả tích hợp trên cùng nhánh](VIDEO-FIELD-CONVERGENCE.md)

## Kết quả worker thật

| Lấy mẫu | Worker | Inference loop | RSS đỉnh | Frame đã ghi | Detection | Kết quả SRT |
| ---: | ---: | ---: | ---: | ---: | ---: | --- |
| 3 fps | 240,45 s | 38,55 s | 479 MiB | 575 | 801 | EXTRACTED_VALID |
| 5 fps | 242,80 s | 53,65 s | 486 MiB | 958 | 1.393 | EXTRACTED_VALID |

Các con số detection là lượt dự đoán theo frame, không phải số defect duy nhất. 3 fps có 18 longitudinal crack, 581 transverse crack, 5 pothole, 154 oblique crack, 42 repair và 1 alligator crack. 5 fps có 35, 1.033, 4, 236, 78 và 7 tương ứng. Cần PM đối chiếu bbox/timestamp để kết luận lỗi mới, bỏ sót hoặc báo trùng. 5 fps tạo thêm 383 frame. Tổng dung lượng ảnh JPEG tăng từ 248,66 lên 413,53 MiB (+66,3%). Mỗi cấu hình có một lượt đo thành công. Lượt 3 fps có chạy một số test .NET đồng thời trên máy chủ Docker. Chênh lệch thời gian worker 2,35 giây chưa đủ để dự báo độ trễ trên Ubuntu.

Tệp kết quả: [3 fps](../../../dji0162-benchmark-20261203/result-3.json), [5 fps](../../../dji0162-benchmark-20261203/result-5.json), [detection 3 fps](../../../dji0162-benchmark-20261203/detections-3.json), [detection 5 fps](../../../dji0162-benchmark-20261203/detections-5.json). Các đường dẫn là hồ sơ local ngoài repo.

## Bản xem trước không tiếng

Đã tạo [preview.mp4](../../../dji0162-benchmark-20261203/preview.mp4), một stream H.264 720p yuv420p, không có audio, 17.459.651 byte. Nguồn 837.890.547 byte, giảm 97,92%. Lệnh Docker chạy FFmpeg hoàn tất trong 82,86 giây với giới hạn 2 CPU. Kiểm tra đạt stream duy nhất, giữ số frame, SHA nguồn và moov đứng trước mdat.

Các yêu cầu Range trả HTTP 206 ở cả bốn lượt phát trong Edge.

| Tốc độ mô phỏng | Tệp | Bắt đầu phát | Tiến trong 5 s | Chờ | Seek tới 129 s |
| ---: | --- | ---: | ---: | ---: | ---: |
| 1,05 Mbps | nguồn | 13.639 ms | 0,34 s | 2 | 9.611 ms |
| 1,05 Mbps | preview | 848 ms | 5,01 s | 0 | 1.580 ms |
| 1,93 Mbps | nguồn | 7.470 ms | 0,39 s | 2 | 5.249 ms |
| 1,93 Mbps | preview | 488 ms | 5,00 s | 0 | 895 ms |

Đây là lợi ích của bản phát lại trên loopback, chưa phải cam kết tốc độ public. Cần đo lại qua public proxy/TLS, MinIO private và một thiết bị Mobile. Không dùng preview cho inference, giữ video gốc và frame/bbox đầy đủ cho thẩm định.

## Bản xem trước 1080p, giảm khoảng 50%

Bản 720p phía trên là phép đo ban đầu. Profile `silent-h264-1080-half-v2` tạo MP4 H.264 không tiếng với bitrate tính theo dung lượng và thời lượng clip. FFprobe xác nhận DJI_0162 gốc và bản API phát cùng có 1.920 × 1.080 pixel, 24.000/1.001 FPS (~23,976), 4.593 frame và thời lượng 191,566 giây. Dung lượng giảm từ 837.890.547 xuống 417.608.994 byte (50,16%).

Rà soát cấu hình và tệp đầu ra đạt. Kiểm tra Docker local bằng tài khoản PM đọc được metadata `READY`, Range ở đầu và giữa tệp đều trả HTTP 206 cùng ETag. Đọc lại job cũ thấy cùng lần chạy AI, 801 phát hiện và 192 khoảng telemetry. Hai test `VideoPreviewStoreTests` qua. Chưa đo tốc độ phát profile này qua public hoặc trên Mobile.

## Kết luận và phần chưa chạy

Trong phạm vi local, giữ 3 fps cho stack thử vì tạo ít ảnh hơn. Cần PM đối chiếu lỗi thật để đánh giá lợi ích của 5 fps. Clip 0162 vốn chỉ có hình. Các phép đo tốc độ qua public, trên thiết bị Mobile và Ubuntu vẫn chờ thực hiện.
