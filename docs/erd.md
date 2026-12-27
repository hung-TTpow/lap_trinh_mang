# Thiết kế Cơ sở dữ liệu & ERD (Đề tài C09)

Mô hình 4 bảng SQLite (`users`, `lessons`, `attempts`, `phoneme_scores`) sử dụng `Microsoft.Data.Sqlite` với `PRAGMA foreign_keys = ON`.

---

## 1. Sơ đồ ERD

```mermaid
erDiagram
    USERS ||--o{ ATTEMPTS : "thuc_hien"
    USERS ||--o{ LESSONS : "tao_boi"
    LESSONS ||--o{ ATTEMPTS : "duoc_luyen"
    ATTEMPTS ||--o{ PHONEME_SCORES : "chua_diem_am_vi"

    USERS {
        INTEGER id PK
        TEXT username UK
        TEXT password_hash
        TEXT full_name
        TEXT role "learner | admin"
        TEXT created_at
    }

    LESSONS {
        INTEGER id PK
        TEXT text
        TEXT level "beginner | intermediate | advanced"
        INTEGER created_by FK "nullable -> USERS.id"
        TEXT created_at
        TEXT updated_at
    }

    ATTEMPTS {
        INTEGER id PK
        INTEGER user_id FK "-> USERS.id"
        INTEGER lesson_id FK "nullable -> LESSONS.id"
        TEXT lesson_text
        TEXT lesson_level
        REAL overall_score "0..100"
        TEXT result_json
        TEXT created_at
    }

    PHONEME_SCORES {
        INTEGER id PK
        INTEGER attempt_id FK "-> ATTEMPTS.id"
        INTEGER word_index
        TEXT word
        REAL word_score "0..100"
        INTEGER phoneme_index
        TEXT ph
        REAL score "0..100"
        TEXT status "good | fair | bad"
        TEXT tip
    }
```

---

## 2. Chi tiết 4 bảng & Ràng buộc

1. **`users`:** `id` (PK), `username` (UNIQUE), `password_hash`, `full_name`, `role` (`CHECK role IN ('learner','admin')`), `created_at` (ISO-8601 UTC).
2. **`lessons`:** `id` (PK), `text` (`CHECK length(trim(text)) > 0`), `level` (`CHECK level IN ('beginner','intermediate','advanced')`), `created_by` (`ON DELETE SET NULL`), `created_at`, `updated_at`.
3. **`attempts`:** `id` (PK), `user_id` (`ON DELETE CASCADE`), `lesson_id` (`ON DELETE SET NULL`), `lesson_text`, `lesson_level`, `overall_score` (`0..100`), `result_json`, `created_at`.
4. **`phoneme_scores`:** `id` (PK), `attempt_id` (`ON DELETE CASCADE`), `word_index`, `word`, `word_score` (`0..100`), `phoneme_index`, `ph`, `score` (`0..100`), `status` (`good | fair | bad`), `tip`.

---

## 3. Chỉ mục (Indexes)

- `idx_attempts_user_created` trên `attempts(user_id, created_at DESC, id DESC)` — tăng tốc `GET /api/attempts`.
- `idx_attempts_user_lesson` trên `attempts(user_id, lesson_id)` — tăng tốc lọc theo bài luyện.
- `idx_phoneme_scores_attempt` trên `phoneme_scores(attempt_id)` — tăng tốc join `attempts` và `phoneme_scores`.
- `idx_phoneme_scores_ph_status` trên `phoneme_scores(ph, status)` — tăng tốc thống kê âm vị sai tại `GET /api/stats`.
