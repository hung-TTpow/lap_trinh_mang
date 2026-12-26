# Hệ thống luyện và chấm phát âm tiếng Anh trực tuyến (C09)

Đồ án môn Lập trình mạng - Nhóm 4

## 1. Giới thiệu
Người học tiếng Anh thường không biết mình phát âm sai âm nào. Dự án xây dựng một trang web cho phép người học đọc câu mẫu vào micro, sau đó hệ thống chấm điểm từng âm, chỉ ra âm sai và gợi ý cách sửa.

## 2. Chức năng dự kiến
- Đăng ký, đăng nhập.
- Xem và chọn bài luyện, nghe câu mẫu.
- Thu âm và gửi âm thanh lên server.
- Xem điểm từng âm, từng từ, cả câu và gợi ý sửa.
- Xem lịch sử luyện và các âm hay sai.
- Quản trị viên thêm, sửa, xóa bài luyện.

## 3. Cách hoạt động
1. Người học chọn một câu và bấm ghi âm.
2. Trình duyệt gửi âm thanh lên server qua WebSocket.
3. Server kiểm tra rồi chuyển cho phần chấm điểm.
4. Kết quả được lưu lại và gửi về trình duyệt.

Tài khoản, bài luyện và lịch sử được quản lý qua REST API.

## 4. Công nghệ dự kiến
| Phần | Công nghệ |
|---|---|
| Server | C#, ASP.NET Core |
| Truyền âm thanh | WebSocket |
| Quản lý dữ liệu | REST API, SQLite |
| Chấm phát âm | Mô hình wav2vec2 chạy bằng ONNX Runtime |
| Giao diện | HTML, CSS, JavaScript |

Định dạng âm thanh: PCM 16-bit, 16 kHz, mono.

## 5. Mục tiêu đánh giá
- Phản hồi dưới 3 giây cho câu khoảng 5 giây.
- So sánh điểm của máy với điểm giáo viên trên bộ câu mẫu.

## 6. Quy định dữ liệu
- Chỉ dùng âm thanh công khai hoặc tự thu khi người nói đồng ý.
- Không nhận diện danh tính người nói.
- Không nhân bản giọng người thật.

## 7. Phân công
| Thành viên | Phần việc | Nhánh | Thư mục |
|---|---|---|---|
| Nguyễn Lâm Hữu Hùng | WebSocket server | feature/websocket-server | C09.Server |
| Nguyễn Mạnh Hùng | Chấm phát âm | feature/scoring | C09.Server/Scoring |
| Trương Hoàng Việt Hùng | Giao diện, thu âm | feature/client-web | C09.Server/wwwroot |
| Ngô Phú Minh Hùng | REST API, CSDL | feature/api-database | C09.Server/Api |

## 8. Cách chạy
Cần cài .NET SDK.

```bash
git clone <link-repo>
cd C09_Project_N4
dotnet run --project C09.Server
```
Mở địa chỉ `http://localhost:...` hiện trong terminal.

## 9. Quy trình làm việc
- Mỗi người chỉ làm trên nhánh của mình.
- Làm xong thì push và tạo Pull Request vào `main`.
- Một bạn khác xem lại rồi mới gộp.