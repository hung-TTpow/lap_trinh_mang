# Đặc tả REST API & Giao tiếp C# cho C09.Server — Đề tài C09

- **Base prefix:** `/api`
- **Xác thực:** `Authorization: Bearer <access_token>` (JWT HS256)
- **Định dạng dữ liệu:** JSON (`snake_case` đồng nhất với frontend JS & giao kèo nhóm)

---

## 1. Tài khoản & Xác thực

### `POST /api/register`
Tạo tài khoản mới (luôn gán `role = "learner"`).

**Request:**
```json
{
  "username": "minhhung",
  "password": "StrongPassword123",
  "full_name": "Ngô Phú Minh Hùng"
}
```
**Response `201 Created`:** `{"id": 2, "username": "minhhung", "full_name": "Ngô Phú Minh Hùng", "role": "learner", "created_at": "..."}`  
**Lỗi:** `409 Conflict` (trùng `username`), `422 Unprocessable Entity` (dữ liệu không hợp lệ).

### `POST /api/login`
Đăng nhập lấy bearer token.

**Request:** `{"username": "minhhung", "password": "StrongPassword123"}`  
**Response `200 OK`:**
```json
{
  "access_token": "<jwt_token>",
  "token_type": "bearer",
  "expires_in": 86400,
  "user": {
    "id": 2,
    "username": "minhhung",
    "full_name": "Ngô Phú Minh Hùng",
    "role": "learner",
    "created_at": "..."
  }
}
```
**Lỗi:** `401 Unauthorized` (sai tài khoản/mật khẩu), `422 Unprocessable Entity` (thiếu trường hoặc sai định dạng JSON).

---

## 2. Quản lý bài luyện (`/api/lessons`)

- `GET /api/lessons?level=beginner&limit=100&offset=0` → `200 OK` danh sách `{id, text, level, created_at, updated_at}` (hệ thống tự seed sẵn 24 câu mẫu), `422 Unprocessable Entity` nếu `level` hoặc tham số phân trang không hợp lệ.
- `GET /api/lessons/{id}` → `200 OK` hoặc `404 Not Found`.
- `POST /api/lessons` *(chỉ `admin`)* → body `{"text": "...", "level": "beginner|intermediate|advanced"}` (`level` mặc định `"beginner"` nếu không truyền) → `201 Created` / `401` / `403` / `422`.
- `PUT /api/lessons/{id}` *(chỉ `admin`)* → body chứa `text` và/hoặc `level` → `200 OK` / `401` / `403` / `404` / `422`.
- `DELETE /api/lessons/{id}` *(chỉ `admin`)* → `200 OK` `{"deleted": true, "id": 25}` / `401` / `403` / `404`.

---

## 3. Lịch sử & Thống kê cá nhân

> Cả 3 endpoint bắt buộc `Authorization: Bearer <token>` và **chỉ trả dữ liệu của chính chủ sở hữu token**. Tham số phân trang/giới hạn không hợp lệ trả `422 Unprocessable Entity`.

- `GET /api/attempts?lesson_id=1&limit=20&offset=0` → danh sách các lần luyện mới nhất trước:
  `[{"id", "lesson_id", "lesson_text", "lesson_level", "overall", "words": [...], "created_at"}]`.
- `GET /api/attempts/{id}` → chi tiết một lần luyện thuộc người dùng hiện tại (`404` nếu không tồn tại hoặc thuộc người dùng khác).
- `GET /api/stats?limit=10` →
```json
{
  "total_attempts": 2,
  "average_overall": 73.0,
  "best_overall": 76.0,
  "latest_overall": 76.0,
  "weak_phonemes": [
    {
      "ph": "TH",
      "total_count": 2,
      "bad_count": 2,
      "fair_count": 0,
      "good_count": 0,
      "mispronounced_count": 2,
      "error_rate": 100.0,
      "avg_score": 40.0,
      "latest_tip": "Place tongue gently between teeth"
    }
  ]
}
```

---

## 4. Giao diện C# cho `C09.Server` (`Program.cs` / WebSocket `/ws`)

Trong `C09.Server/Program.cs`:
```csharp
using C09.Server.Api;

builder.Services.AddC09Api(builder.Configuration);
...
app.InitializeC09Database();
app.MapC09ApiEndpoints();
```

Trong `C09.Server/Program.cs` hiện đã đăng ký `AddC09Api`, `InitializeC09Database` và `MapC09ApiEndpoints` (phần `/ws` hiện tại trên `main` mới kiểm tra bản tin thử `token: "demo"`, `lesson_id: 1` và đọc luồng PCM đến `stop` để không xung đột khi ghép nhánh với `feature/websocket-server`). Khi hoàn thiện nối `/ws` thật với `Api` và `Scoring` theo sơ đồ `docs/diagrams/so-do-hoat-dong-websocket-server.png`, inject `ApiService` từ DI và nối vào đúng 2 điểm trên luồng hoạt động:
- **Giai đoạn `1. Kết nối` (`Token và bài hợp lệ?`):**
  - `UserPublic? user = api.GetUser(token);` — trả `null` nếu token sai/hết hạn → `/ws` gửi `error` (`UNAUTHORIZED`) và kết thúc.
  - `LessonOut? lesson = api.GetLesson(lessonId);` — trả `null` nếu không có bài → `/ws` gửi `error` (`LESSON_NOT_FOUND`) và kết thúc.
- **Giai đoạn `3. Chấm điểm` (`Lưu kết quả`):**
  - `SavedAttemptResult saved = api.SaveAttempt(user.Id, lesson.Id, scoringResult);` — `ApiService` đã hỗ trợ truyền trực tiếp `C09.Server.Scoring.ScoringResult` trả về từ `PronunciationScorer.Score(...)` (không cần chuyển đổi thủ công), kiểm tra `overall` (`0..100`), `status` (`good|fair|bad`) và lưu nguyên tử vào SQLite trước khi gửi `result`. Ném `ArgumentException` nếu dữ liệu đầu vào hoặc tham chiếu không hợp lệ.
