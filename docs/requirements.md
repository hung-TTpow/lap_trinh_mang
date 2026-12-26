# Đặc tả yêu cầu hệ thống — Phân hệ REST API & Cơ sở dữ liệu (Đề tài C09)

- **Đề tài:** C09 — Hệ thống luyện và chấm phát âm tiếng Anh trực tuyến
- **Môn học:** Lập trình mạng (Nhóm 4)
- **Phân hệ phụ trách:** REST API, cơ sở dữ liệu, kiểm thử (`C09.Server/Api`, `C09.Tests`, `docs/`)
- **Thành viên phụ trách:** Ngô Phú Minh Hùng (`feature/api-database`)
- **Nền tảng & công nghệ:** C# / ASP.NET Core (.NET 10.0), Microsoft.Data.Sqlite

---

## 1. Tổng quan & Phạm vi tích hợp

Theo cấu trúc dự án `C09_Project_N4`, 4 phân hệ phối hợp trong cùng ứng dụng ASP.NET Core (`C09.Server`):

| Thư mục / Thành phần | Vai trò | Giao tiếp với phân hệ `C09.Server/Api` |
|---|---|---|
| `C09.Server/wwwroot` | Giao diện web thu âm PCM & hiển thị kết quả | Gọi các endpoint REST `/api/*` và WebSocket `/ws` |
| `C09.Server` (`Program.cs`) | Host ASP.NET Core & WebSocket `/ws` | Gọi `AddC09Api`, `InitializeC09Database`, `MapC09ApiEndpoints` và `GetUser`, `GetLesson`, `SaveAttempt` |
| `C09.Server/Scoring` | Chấm phát âm `wav2vec2` (ONNX Runtime) | Trả kết quả cấu trúc chuẩn (`overall`, `words`, `phonemes`) để `SaveAttempt` lưu vào SQLite |
| `C09.Server/Api` | Tài khoản, bài luyện, lịch sử, thống kê, SQLite | Cung cấp REST endpoints + dịch vụ `ApiService` cho WebSocket server |

---

## 2. Tác nhân (Actors)

1. **Khách chưa đăng nhập (Guest):** Đăng ký tài khoản mới (`learner`), đăng nhập, xem danh sách/chi tiết bài luyện.
2. **Người học (`learner`):** Đăng nhập lấy token, xem bài luyện, luyện phát âm qua WebSocket `/ws`, xem lịch sử và thống kê âm hay sai **của riêng mình**.
3. **Quản trị viên (`admin`):** Thêm, sửa, xóa bài luyện. Khi xem `/api/attempts` và `/api/stats` vẫn chỉ xem dữ liệu của chính mình (cô lập tuyệt đối lịch sử giữa các tài khoản).
4. **WebSocket Handler (`C09.Server`):** Gọi `GetUser(token)`, `GetLesson(lessonId)` và `SaveAttempt(userId, lessonId, result)` khi xử lý phiên chấm phát âm `/ws`.

---

## 3. Yêu cầu chức năng (Functional Requirements)

- **FR-01 — Đăng ký tài khoản (`POST /api/register`):** Nhận `username`, `password`, `full_name` (tùy chọn). Băm mật khẩu bằng `PBKDF2-HMAC-SHA256` kèm salt ngẫu nhiên. Luôn gán `role = "learner"`, bỏ qua mọi cố gắng gửi kèm `role = "admin"`. Trả `409 Conflict` nếu trùng `username`, `422 Unprocessable Entity` nếu đầu vào không hợp lệ.
- **FR-02 — Đăng nhập (`POST /api/login`):** Đối chiếu mật khẩu hằng thời gian, trả JWT `HS256` (`access_token`, `token_type: "bearer"`, `expires_in`, `user`), hoặc `401 Unauthorized` nếu sai thông tin.
- **FR-03 — Xem danh sách & chi tiết bài luyện (`GET /api/lessons`, `GET /api/lessons/{id}`):** Hỗ trợ lọc theo `level` (`beginner | intermediate | advanced`), phân trang (`limit`, `offset`). Khi khởi tạo SQLite, hệ thống tự seed **ít nhất 20 câu mẫu** (mặc định 24 câu). Trả `404` nếu không tìm thấy `id`.
- **FR-04 — Quản trị bài luyện (`POST /api/lessons`, `PUT /api/lessons/{id}`, `DELETE /api/lessons/{id}`):** Yêu cầu token hợp lệ (`401`) và vai trò `admin` (`403 Forbidden` đối với `learner`).
- **FR-05 — Cầu nối cho WebSocket server (`ApiService`):**
  - `GetUser(string token)` → `UserPublic?`
  - `GetLesson(int lessonId)` → `LessonOut?`
  - `SaveAttempt(int userId, int lessonId, ScoringResult result)` → `SavedAttemptResult`
- **FR-06 — Lịch sử luyện tập cá nhân (`GET /api/attempts`, `GET /api/attempts/{id}`):** Bắt buộc xác thực (`401`), luôn lọc theo `user_id` từ token, không cho phép xem lịch sử của người dùng khác (`404` khi truy cập ID của người khác).
- **FR-07 — Thống kê âm hay sai (`GET /api/stats`):** Bắt buộc xác thực (`401`), tổng hợp `total_attempts`, `average_overall`, `best_overall`, `latest_overall` và danh sách `weak_phonemes` (`status` là `bad` hoặc `fair`) chỉ từ dữ liệu của chính người dùng đó.

---

## 4. Đặc tả Use Case

| Mã | Tên Use Case | Tác nhân | Luồng chính | Ngoại lệ chính |
|---|---|---|---|---|
| **UC-01** | Đăng ký tài khoản | Guest | Gửi `POST /api/register` → chuẩn hóa `username`, băm mật khẩu, lưu `role='learner'` → trả `201 Created`. | Trùng `username` (`409`); dữ liệu sai quy tắc (`422`). |
| **UC-02** | Đăng nhập | Guest | Gửi `POST /api/login` → đối chiếu hash → cấp JWT `HS256` → trả `200 OK`. | Sai tài khoản/mật khẩu (`401`). |
| **UC-03** | Xem bài luyện | Guest / Learner / Admin | Gửi `GET /api/lessons` hoặc `GET /api/lessons/{id}` → nhận danh sách/chi tiết `{id, text, level, created_at, updated_at}`. | Không tìm thấy `id` (`404`). |
| **UC-04** | Quản lý bài luyện | Admin | Gửi `POST`/`PUT`/`DELETE /api/lessons` kèm `Bearer token` → kiểm tra `role=='admin'` → cập nhật SQLite. | Thiếu/hỏng token (`401`); không phải `admin` (`403`); bài không tồn tại (`404`). |
| **UC-05** | Lưu kết quả phiên `/ws` | C09.Server | Gọi `GetUser(token)` & `GetLesson(lessonId)` ở bước `start`; sau khi chấm âm gọi `SaveAttempt(userId, lessonId, result)`. | Token sai → `UNAUTHORIZED`; bài không tồn tại → `LESSON_NOT_FOUND`; dữ liệu điểm sai → ném `ArgumentException`. |
| **UC-06** | Xem lịch sử luyện tập | Learner / Admin | Gửi `GET /api/attempts` kèm `Bearer token` → trả danh sách lần luyện của chính `current_user.id`. | Thiếu/hỏng token (`401`). |
| **UC-07** | Xem thống kê âm hay sai | Learner / Admin | Gửi `GET /api/stats` kèm `Bearer token` → tổng hợp âm hay sai của chính `current_user.id`. | Thiếu/hỏng token (`401`); chưa có lần luyện → trả `total_attempts = 0`, `weak_phonemes = []`. |

---

## 5. Quy tắc dữ liệu & Quyền riêng tư

1. `username`: 3–50 ký tự thuộc `[a-z0-9_.-]` (chuẩn hóa chữ thường); `password`: 6–128 ký tự không toàn khoảng trắng; `full_name`: tối đa 100 ký tự; `role` thuộc `{"learner", "admin"}`.
2. `lessons.text`: 1–500 ký tự không rỗng (tự chuẩn hóa khoảng trắng thừa); `lessons.level` thuộc `{"beginner", "intermediate", "advanced"}`. DTO trả về gồm `{id, text, level, created_at, updated_at}`.
3. `overall` và `score`: số trong `[0, 100]`; `phonemes[].status` thuộc `{"good", "fair", "bad"}` (`bad` và `fair` đều được tính vào thống kê âm cần luyện lại tại `GET /api/stats`).
4. Khi xóa bài luyện (`DELETE /api/lessons/{id}`), cột `attempts.lesson_id` chuyển về `NULL` (`ON DELETE SET NULL`), giữ nguyên `lesson_text` và `lesson_level` để bảo toàn lịch sử người học.
5. Âm thanh PCM 16-bit, 16 kHz, mono (tối đa 15 giây, đã kiểm chứng hợp đồng trên harness `C09.Tests`) chỉ xử lý tạm khi chấm điểm, không lưu tệp ghi âm trong CSDL của `Api`, không nhận diện danh tính người nói và không nhân bản giọng người thật. Ghi chú: `C09.Server/Program.cs` hiện giữ nguyên endpoint `/ws` mẫu của Hữu Hùng để không gây xung đột merge; phần gọi `GetUser`/`GetLesson`/`SaveAttempt` sẽ nối vào khi ghép với `feature/websocket-server`.
