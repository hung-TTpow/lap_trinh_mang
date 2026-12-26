# Checklist Bảo mật & Quyền riêng tư — Đề tài C09

## 1. Xác thực & Mật khẩu
- [x] **Không lưu mật khẩu thô:** Băm một chiều bằng `PBKDF2-HMAC-SHA256` (`600,000` vòng lặp) kèm salt ngẫu nhiên 16 byte (`RandomNumberGenerator.GetBytes(16)`).
- [x] **So sánh hằng thời gian:** Đối chiếu hash mật khẩu và chữ ký JWT dùng `CryptographicOperations.FixedTimeEquals`; khi không tìm thấy username vẫn chạy hash giả để giảm rò rỉ thời gian.
- [x] **Không lộ `password_hash`:** Các DTO trả về (`UserPublic`, `TokenResponse`) và `GetUser` đều loại trừ cột `password_hash`.
- [x] **Token có chữ ký & hết hạn:** JWT `HS256` kiểm tra `alg == "HS256"`, chữ ký HMAC và `exp > now`.
- [ ] **Đổi secret & mật khẩu admin khi triển khai:** Đặt biến môi trường `JWT_SECRET` (tối thiểu 32 ký tự ngẫu nhiên) và đổi `ADMIN_PASSWORD` trước khi chạy môi trường thật.

## 2. Phân quyền & Cô lập dữ liệu
- [x] **Chặn leo thang quyền khi đăng ký:** `POST /api/register` luôn gán `role = "learner"`.
- [x] **Chỉ quản trị viên được sửa kho bài luyện:** `POST`, `PUT`, `DELETE /api/lessons` kiểm tra `role == "admin"` (`403 Forbidden` với `learner`, `401 Unauthorized` khi chưa đăng nhập).
- [x] **Người này không xem được lịch sử người khác:** `GET /api/attempts`, `GET /api/attempts/{id}` và `GET /api/stats` chỉ truy vấn theo `user_id` trích từ token, bỏ qua mọi tham số `?user_id=...` giả mạo và trả `404` khi truy cập ID của người dùng khác (kể cả `admin`).

## 3. An toàn SQLite & Dữ liệu đầu vào
- [x] **Chống SQL Injection:** 100% câu truy vấn `Microsoft.Data.Sqlite` dùng tham số ràng buộc (`SqliteParameter`).
- [x] **Khóa ngoại thực sự:** Mọi kết nối đều bật `PRAGMA foreign_keys = ON`.
- [x] **Giao dịch nguyên tử:** `SaveAttempt` ghi `attempts` và `phoneme_scores` trong cùng một `SqliteTransaction`.

## 4. Tích hợp WebSocket & Quyền riêng tư âm thanh
- [ ] **Xác thực trước khi nhận audio (kiểm chứng khi ghép phần `/ws` hoàn chỉnh của Hữu Hùng):** `/ws` cần gọi `api.GetUser(token)` và `api.GetLesson(lessonId)` ở bước `start` trước khi trả `ready` (đã kiểm thử end-to-end với harness trong `C09.Tests`).
- [ ] **Giới hạn âm thanh & xóa file tạm (kiểm chứng khi ghép phần `/ws` + `Scoring`):** Giới hạn PCM 16-bit 16 kHz mono tối đa 15 giây (`<= 480,000` bytes), trả `BAD_AUDIO` khi sai định dạng và xóa WAV tạm ngay sau khi chấm.
- [x] **Không lưu tệp giọng nói trong DB `Api` & không nhận diện danh tính người nói.**
- [ ] **HTTPS / WSS khi triển khai công khai:** Bọc sau reverse proxy TLS để bảo vệ bearer token và luồng âm thanh.
