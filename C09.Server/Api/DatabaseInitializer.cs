using Microsoft.Data.Sqlite;

namespace C09.Server.Api;

/// <summary>
/// Creates SQLite schema (users, lessons, attempts, phoneme_scores) and idempotently seeds starter data.
/// </summary>
public static class DatabaseInitializer
{
    public static readonly (string Text, string Level)[] SeedLessons =
    [
        // Beginner (8)
        ("The cat sits on the mat.", "beginner"),
        ("Good morning, how are you today?", "beginner"),
        ("She sells fresh fish at the shop.", "beginner"),
        ("Please close the door softly.", "beginner"),
        ("I like drinking hot tea in winter.", "beginner"),
        ("My brother lives near the green park.", "beginner"),
        ("Thank you very much for your help.", "beginner"),
        ("We read five books every month.", "beginner"),
        // Intermediate (8)
        ("Think carefully before making this decision.", "intermediate"),
        ("The weather this Thursday looks rather pleasant.", "intermediate"),
        ("Can you check the schedule for Tuesday morning?", "intermediate"),
        ("Children enjoy playing games together outside.", "intermediate"),
        ("Practice speaking clearly at a steady pace.", "intermediate"),
        ("Voice quality depends on breath control and stress.", "intermediate"),
        ("He watched a strange movie about space travel.", "intermediate"),
        ("Several students finished their projects early.", "intermediate"),
        // Advanced (8)
        ("Thirty-three thousand feathers drifted through the air.", "advanced"),
        ("She thoroughly appreciates authentic pronunciation feedback.", "advanced"),
        ("Technology transforms the way people communicate worldwide.", "advanced"),
        ("Accurate rhythm and intonation make speech sound natural.", "advanced"),
        ("Judges measured every subtle difference in vowel length.", "advanced"),
        ("The enthusiastic researcher presented three complex theories.", "advanced"),
        ("Consistent daily practice strengthens muscle memory quickly.", "advanced"),
        ("Although the challenge was tough, they achieved great results.", "advanced")
    ];

    private static string SqlIn(string[] values) =>
        string.Join(", ", values.Select(v => $"'{v}'"));

    private static readonly string[] SchemaStatements =
    [
        $"""
        CREATE TABLE IF NOT EXISTS users (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            username TEXT NOT NULL UNIQUE,
            password_hash TEXT NOT NULL,
            full_name TEXT NOT NULL DEFAULT '',
            role TEXT NOT NULL CHECK (role IN ({SqlIn(ApiOptions.ValidRoles)})),
            created_at TEXT NOT NULL
        );
        """,
        $"""
        CREATE TABLE IF NOT EXISTS lessons (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            text TEXT NOT NULL CHECK (length(trim(text)) > 0),
            level TEXT NOT NULL CHECK (level IN ({SqlIn(ApiOptions.ValidLevels)})),
            created_by INTEGER REFERENCES users(id) ON DELETE SET NULL,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS attempts (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
            lesson_id INTEGER REFERENCES lessons(id) ON DELETE SET NULL,
            lesson_text TEXT NOT NULL,
            lesson_level TEXT NOT NULL,
            overall_score REAL NOT NULL CHECK (overall_score >= 0 AND overall_score <= 100),
            result_json TEXT NOT NULL,
            created_at TEXT NOT NULL
        );
        """,
        $"""
        CREATE TABLE IF NOT EXISTS phoneme_scores (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            attempt_id INTEGER NOT NULL REFERENCES attempts(id) ON DELETE CASCADE,
            word_index INTEGER NOT NULL CHECK (word_index >= 0),
            word TEXT NOT NULL,
            word_score REAL NOT NULL CHECK (word_score >= 0 AND word_score <= 100),
            phoneme_index INTEGER NOT NULL CHECK (phoneme_index >= 0),
            ph TEXT NOT NULL,
            score REAL NOT NULL CHECK (score >= 0 AND score <= 100),
            status TEXT NOT NULL CHECK (status IN ({SqlIn(ApiOptions.ValidPhonemeStatuses)})),
            tip TEXT NOT NULL DEFAULT ''
        );
        """,
        "CREATE INDEX IF NOT EXISTS idx_attempts_user_created ON attempts(user_id, created_at DESC, id DESC);",
        "CREATE INDEX IF NOT EXISTS idx_attempts_user_lesson ON attempts(user_id, lesson_id);",
        "CREATE INDEX IF NOT EXISTS idx_phoneme_scores_attempt ON phoneme_scores(attempt_id);",
        "CREATE INDEX IF NOT EXISTS idx_phoneme_scores_ph_status ON phoneme_scores(ph, status);"
    ];

    public static SqliteConnection OpenConnection(string dbPath)
    {
        var directory = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var connString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Pooling = false
        }.ToString();
        var conn = new SqliteConnection(connString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    public static void InitializeDatabase(
        ApiOptions options,
        bool seedLessons = true,
        bool seedAdmin = true)
    {
        if (string.IsNullOrWhiteSpace(options.AdminPassword))
        {
            throw new InvalidOperationException("AdminPassword must not be blank.");
        }

        using var conn = OpenConnection(options.DatabasePath);
        using var tx = conn.BeginTransaction();

        foreach (var statement in SchemaStatements)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = statement;
            cmd.ExecuteNonQuery();
        }

        var now = DateTimeOffset.UtcNow.ToString("O");
        long? adminId = null;

        if (seedAdmin)
        {
            using var findAdmin = conn.CreateCommand();
            findAdmin.Transaction = tx;
            findAdmin.CommandText = "SELECT id FROM users WHERE username = $username;";
            findAdmin.Parameters.AddWithValue("$username", options.AdminUsername);
            var existing = findAdmin.ExecuteScalar();

            if (existing is null || existing == DBNull.Value)
            {
                using var insertAdmin = conn.CreateCommand();
                insertAdmin.Transaction = tx;
                insertAdmin.CommandText = """
                    INSERT INTO users (username, password_hash, full_name, role, created_at)
                    VALUES ($username, $passwordHash, $fullName, 'admin', $createdAt);
                    SELECT last_insert_rowid();
                    """;
                insertAdmin.Parameters.AddWithValue("$username", options.AdminUsername);
                insertAdmin.Parameters.AddWithValue("$passwordHash", SecurityService.HashPassword(options.AdminPassword));
                insertAdmin.Parameters.AddWithValue("$fullName", options.AdminFullName);
                insertAdmin.Parameters.AddWithValue("$createdAt", now);
                adminId = Convert.ToInt64(insertAdmin.ExecuteScalar());
            }
            else
            {
                adminId = Convert.ToInt64(existing);
            }
        }

        if (seedLessons)
        {
            using var countCmd = conn.CreateCommand();
            countCmd.Transaction = tx;
            countCmd.CommandText = "SELECT COUNT(*) FROM lessons;";
            var lessonCount = Convert.ToInt32(countCmd.ExecuteScalar());

            if (lessonCount == 0)
            {
                foreach (var (text, level) in SeedLessons)
                {
                    using var insertLesson = conn.CreateCommand();
                    insertLesson.Transaction = tx;
                    insertLesson.CommandText = """
                        INSERT INTO lessons (text, level, created_by, created_at, updated_at)
                        VALUES ($text, $level, $createdBy, $createdAt, $updatedAt);
                        """;
                    insertLesson.Parameters.AddWithValue("$text", text);
                    insertLesson.Parameters.AddWithValue("$level", level);
                    insertLesson.Parameters.AddWithValue("$createdBy", adminId.HasValue ? adminId.Value : DBNull.Value);
                    insertLesson.Parameters.AddWithValue("$createdAt", now);
                    insertLesson.Parameters.AddWithValue("$updatedAt", now);
                    insertLesson.ExecuteNonQuery();
                }
            }
        }

        tx.Commit();
    }
}
