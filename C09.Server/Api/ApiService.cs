using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace C09.Server.Api;

/// <summary>
/// Core business logic for authentication, lessons CRUD, WebSocket bridge helpers,
/// attempt history, and phoneme error statistics.
/// </summary>
public sealed class ApiService
{
    private static readonly string DummyPasswordHash = SecurityService.HashPassword("timing-padding-dummy-secret");
    private readonly ApiOptions _options;

    public ApiService(ApiOptions options)
    {
        _options = options;
    }

    public UserPublic RegisterUser(RegisterRequest request)
    {
        var username = DomainValidators.NormalizeAndValidateUsername(request.Username);
        var password = DomainValidators.ValidatePassword(request.Password);
        var fullName = DomainValidators.ValidateFullName(request.FullName);

        var passwordHash = SecurityService.HashPassword(password);
        var now = DateTimeOffset.UtcNow.ToString("O");

        using var conn = DatabaseInitializer.OpenConnection(_options.DatabasePath);
        try
        {
            using var insert = conn.CreateCommand();
            insert.CommandText = """
                INSERT INTO users (username, password_hash, full_name, role, created_at)
                VALUES ($username, $passwordHash, $fullName, 'learner', $createdAt);
                SELECT last_insert_rowid();
                """;
            insert.Parameters.AddWithValue("$username", username);
            insert.Parameters.AddWithValue("$passwordHash", passwordHash);
            insert.Parameters.AddWithValue("$fullName", fullName);
            insert.Parameters.AddWithValue("$createdAt", now);

            var id = Convert.ToInt32(insert.ExecuteScalar());
            return new UserPublic(id, username, fullName, "learner", now);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new ApiException(409, "Username already exists");
        }
    }

    public TokenResponse AuthenticateUser(LoginRequest request)
    {
        var username = (request.Username ?? string.Empty).Trim().ToLowerInvariant();
        var password = request.Password ?? string.Empty;

        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
        {
            throw new ApiException(422, "username and password are required");
        }

        using var conn = DatabaseInitializer.OpenConnection(_options.DatabasePath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, username, password_hash, full_name, role, created_at
            FROM users
            WHERE username = $username;
            """;
        cmd.Parameters.AddWithValue("$username", username);

        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            SecurityService.VerifyPassword(password, DummyPasswordHash);
            throw new ApiException(401, "Invalid username or password");
        }

        var id = reader.GetInt32(0);
        var dbUsername = reader.GetString(1);
        var passwordHash = reader.GetString(2);
        var fullName = reader.GetString(3);
        var role = reader.GetString(4);
        var createdAt = reader.GetString(5);

        if (!SecurityService.VerifyPassword(password, passwordHash))
        {
            throw new ApiException(401, "Invalid username or password");
        }

        var token = SecurityService.CreateAccessToken(id, dbUsername, role, _options);
        var user = new UserPublic(id, dbUsername, fullName, role, createdAt);
        return new TokenResponse(token, "bearer", _options.TokenTtlSeconds, user);
    }

    /// <summary>
    /// Server bridge helper: validate a token and return the active user, or null when invalid.
    /// </summary>
    public UserPublic? GetUser(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var rawToken = token.Trim();
        if (rawToken.StartsWith("bearer ", StringComparison.OrdinalIgnoreCase))
        {
            rawToken = rawToken[7..].Trim();
        }

        var payload = SecurityService.DecodeAccessToken(rawToken, _options);
        if (payload is null)
        {
            return null;
        }

        using var conn = DatabaseInitializer.OpenConnection(_options.DatabasePath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, username, full_name, role, created_at
            FROM users
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", payload.UserId);

        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new UserPublic(
            reader.GetInt32(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4));
    }

    public List<LessonOut> ListLessons(string? level = null, int limit = 100, int offset = 0)
    {
        string? validatedLevel = null;
        if (!string.IsNullOrWhiteSpace(level))
        {
            validatedLevel = DomainValidators.ValidateLessonLevel(level);
        }

        using var conn = DatabaseInitializer.OpenConnection(_options.DatabasePath);
        using var cmd = conn.CreateCommand();
        if (validatedLevel is not null)
        {
            cmd.CommandText = """
                SELECT id, text, level, created_at, updated_at
                FROM lessons
                WHERE level = $level
                ORDER BY id ASC
                LIMIT $limit OFFSET $offset;
                """;
            cmd.Parameters.AddWithValue("$level", validatedLevel);
        }
        else
        {
            cmd.CommandText = """
                SELECT id, text, level, created_at, updated_at
                FROM lessons
                ORDER BY id ASC
                LIMIT $limit OFFSET $offset;
                """;
        }

        cmd.Parameters.AddWithValue("$limit", limit);
        cmd.Parameters.AddWithValue("$offset", offset);

        var items = new List<LessonOut>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            items.Add(ReadLesson(reader));
        }
        return items;
    }

    /// <summary>
    /// Server bridge helper: load a lesson by ID, or null if not found.
    /// </summary>
    public LessonOut? GetLesson(int lessonId)
    {
        if (lessonId <= 0)
        {
            return null;
        }

        using var conn = DatabaseInitializer.OpenConnection(_options.DatabasePath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, text, level, created_at, updated_at
            FROM lessons
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", lessonId);

        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadLesson(reader) : null;
    }

    public LessonOut CreateLesson(LessonCreateRequest request, int adminUserId)
    {
        var text = DomainValidators.CleanAndValidateLessonText(request.Text);
        var level = DomainValidators.ValidateLessonLevel(request.Level ?? "beginner");
        var now = DateTimeOffset.UtcNow.ToString("O");

        using var conn = DatabaseInitializer.OpenConnection(_options.DatabasePath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO lessons (text, level, created_by, created_at, updated_at)
            VALUES ($text, $level, $createdBy, $createdAt, $updatedAt);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$text", text);
        cmd.Parameters.AddWithValue("$level", level);
        cmd.Parameters.AddWithValue("$createdBy", adminUserId);
        cmd.Parameters.AddWithValue("$createdAt", now);
        cmd.Parameters.AddWithValue("$updatedAt", now);

        var id = Convert.ToInt32(cmd.ExecuteScalar());
        return new LessonOut(id, text, level, now, now);
    }

    public LessonOut UpdateLesson(int lessonId, LessonUpdateRequest request)
    {
        if (request.Text is null && request.Level is null)
        {
            throw new ApiException(422, "at least one of 'text' or 'level' must be provided");
        }

        var nextText = request.Text is not null
            ? DomainValidators.CleanAndValidateLessonText(request.Text)
            : null;
        var nextLevel = request.Level is not null
            ? DomainValidators.ValidateLessonLevel(request.Level)
            : null;

        using var conn = DatabaseInitializer.OpenConnection(_options.DatabasePath);
        using var tx = conn.BeginTransaction();

        string currentText;
        string currentLevel;
        string createdAt;
        using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = """
                SELECT id, text, level, created_at
                FROM lessons
                WHERE id = $id;
                """;
            selectCmd.Parameters.AddWithValue("$id", lessonId);

            using var reader = selectCmd.ExecuteReader();
            if (!reader.Read())
            {
                throw new ApiException(404, "Lesson not found");
            }

            currentText = reader.GetString(1);
            currentLevel = reader.GetString(2);
            createdAt = reader.GetString(3);
        }

        var finalText = nextText ?? currentText;
        var finalLevel = nextLevel ?? currentLevel;
        var updatedAt = DateTimeOffset.UtcNow.ToString("O");

        using (var updateCmd = conn.CreateCommand())
        {
            updateCmd.Transaction = tx;
            updateCmd.CommandText = """
                UPDATE lessons
                SET text = $text, level = $level, updated_at = $updatedAt
                WHERE id = $id;
                """;
            updateCmd.Parameters.AddWithValue("$text", finalText);
            updateCmd.Parameters.AddWithValue("$level", finalLevel);
            updateCmd.Parameters.AddWithValue("$updatedAt", updatedAt);
            updateCmd.Parameters.AddWithValue("$id", lessonId);
            if (updateCmd.ExecuteNonQuery() == 0)
            {
                throw new ApiException(404, "Lesson not found");
            }
        }

        tx.Commit();
        return new LessonOut(lessonId, finalText, finalLevel, createdAt, updatedAt);
    }

    public DeleteLessonResponse DeleteLesson(int lessonId)
    {
        using var conn = DatabaseInitializer.OpenConnection(_options.DatabasePath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM lessons WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", lessonId);
        var affected = cmd.ExecuteNonQuery();

        if (affected == 0)
        {
            throw new ApiException(404, "Lesson not found");
        }

        return new DeleteLessonResponse(true, lessonId);
    }

    /// <summary>
    /// Server bridge helper: validate and persist a pronunciation scoring attempt directly from C09.Server.Scoring.
    /// </summary>
    public SavedAttemptResult SaveAttempt(
        int userId,
        int lessonId,
        C09.Server.Scoring.ScoringResult scoringResult)
    {
        if (scoringResult is null)
        {
            throw new ArgumentException("Scoring result must not be null.", nameof(scoringResult));
        }

        var mapped = new ScoringResult
        {
            Overall = scoringResult.Overall,
            Words = scoringResult.Words.Select(w => new WordResult
            {
                Word = w.Word,
                Score = w.Score,
                Phonemes = w.Phonemes.Select(p => new PhonemeResult
                {
                    Ph = p.Ph,
                    Score = p.Score,
                    Status = p.Status,
                    Tip = p.Tip
                }).ToList()
            }).ToList()
        };

        return SaveAttempt(userId, lessonId, mapped);
    }

    /// <summary>
    /// Server bridge helper: validate and persist a pronunciation scoring attempt and phoneme rows.
    /// </summary>
    public SavedAttemptResult SaveAttempt(int userId, int lessonId, ScoringResult result)
    {
        var validated = DomainValidators.ValidateScoringResult(result);
        var serialized = JsonSerializer.Serialize(validated);
        var now = DateTimeOffset.UtcNow.ToString("O");

        using var conn = DatabaseInitializer.OpenConnection(_options.DatabasePath);
        using var tx = conn.BeginTransaction();

        using (var userCmd = conn.CreateCommand())
        {
            userCmd.Transaction = tx;
            userCmd.CommandText = "SELECT 1 FROM users WHERE id = $userId;";
            userCmd.Parameters.AddWithValue("$userId", userId);
            if (userCmd.ExecuteScalar() is null)
            {
                throw new ArgumentException($"User {userId} not found.", nameof(userId));
            }
        }

        string lessonText;
        string lessonLevel;
        using (var lessonCmd = conn.CreateCommand())
        {
            lessonCmd.Transaction = tx;
            lessonCmd.CommandText = "SELECT text, level FROM lessons WHERE id = $lessonId;";
            lessonCmd.Parameters.AddWithValue("$lessonId", lessonId);
            using var reader = lessonCmd.ExecuteReader();
            if (!reader.Read())
            {
                throw new ArgumentException($"Lesson {lessonId} not found.", nameof(lessonId));
            }
            lessonText = reader.GetString(0);
            lessonLevel = reader.GetString(1);
        }

        int attemptId;
        using (var insertAttempt = conn.CreateCommand())
        {
            insertAttempt.Transaction = tx;
            insertAttempt.CommandText = """
                INSERT INTO attempts (
                    user_id, lesson_id, lesson_text, lesson_level, overall_score, result_json, created_at
                )
                VALUES ($userId, $lessonId, $lessonText, $lessonLevel, $overall, $resultJson, $createdAt);
                SELECT last_insert_rowid();
                """;
            insertAttempt.Parameters.AddWithValue("$userId", userId);
            insertAttempt.Parameters.AddWithValue("$lessonId", lessonId);
            insertAttempt.Parameters.AddWithValue("$lessonText", lessonText);
            insertAttempt.Parameters.AddWithValue("$lessonLevel", lessonLevel);
            insertAttempt.Parameters.AddWithValue("$overall", validated.Overall);
            insertAttempt.Parameters.AddWithValue("$resultJson", serialized);
            insertAttempt.Parameters.AddWithValue("$createdAt", now);
            attemptId = Convert.ToInt32(insertAttempt.ExecuteScalar());
        }

        for (var wordIdx = 0; wordIdx < validated.Words.Count; wordIdx++)
        {
            var wordItem = validated.Words[wordIdx];
            for (var phIdx = 0; phIdx < wordItem.Phonemes.Count; phIdx++)
            {
                var phItem = wordItem.Phonemes[phIdx];
                using var insertPhoneme = conn.CreateCommand();
                insertPhoneme.Transaction = tx;
                insertPhoneme.CommandText = """
                    INSERT INTO phoneme_scores (
                        attempt_id, word_index, word, word_score,
                        phoneme_index, ph, score, status, tip
                    )
                    VALUES (
                        $attemptId, $wordIndex, $word, $wordScore,
                        $phonemeIndex, $ph, $score, $status, $tip
                    );
                    """;
                insertPhoneme.Parameters.AddWithValue("$attemptId", attemptId);
                insertPhoneme.Parameters.AddWithValue("$wordIndex", wordIdx);
                insertPhoneme.Parameters.AddWithValue("$word", wordItem.Word);
                insertPhoneme.Parameters.AddWithValue("$wordScore", wordItem.Score);
                insertPhoneme.Parameters.AddWithValue("$phonemeIndex", phIdx);
                insertPhoneme.Parameters.AddWithValue("$ph", phItem.Ph);
                insertPhoneme.Parameters.AddWithValue("$score", phItem.Score);
                insertPhoneme.Parameters.AddWithValue("$status", phItem.Status);
                insertPhoneme.Parameters.AddWithValue("$tip", phItem.Tip);
                insertPhoneme.ExecuteNonQuery();
            }
        }

        tx.Commit();

        return new SavedAttemptResult(
            attemptId,
            userId,
            lessonId,
            lessonText,
            lessonLevel,
            validated.Overall,
            validated.Words,
            now);
    }

    public List<AttemptOut> ListUserAttempts(
        int userId,
        int? lessonId = null,
        int limit = 20,
        int offset = 0)
    {
        using var conn = DatabaseInitializer.OpenConnection(_options.DatabasePath);
        using var cmd = conn.CreateCommand();
        if (lessonId.HasValue)
        {
            cmd.CommandText = """
                SELECT id, lesson_id, lesson_text, lesson_level, overall_score, result_json, created_at
                FROM attempts
                WHERE user_id = $userId AND lesson_id = $lessonId
                ORDER BY created_at DESC, id DESC
                LIMIT $limit OFFSET $offset;
                """;
            cmd.Parameters.AddWithValue("$lessonId", lessonId.Value);
        }
        else
        {
            cmd.CommandText = """
                SELECT id, lesson_id, lesson_text, lesson_level, overall_score, result_json, created_at
                FROM attempts
                WHERE user_id = $userId
                ORDER BY created_at DESC, id DESC
                LIMIT $limit OFFSET $offset;
                """;
        }

        cmd.Parameters.AddWithValue("$userId", userId);
        cmd.Parameters.AddWithValue("$limit", limit);
        cmd.Parameters.AddWithValue("$offset", offset);

        var attempts = new List<AttemptOut>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            attempts.Add(ReadAttempt(reader));
        }
        return attempts;
    }

    public AttemptOut GetUserAttempt(int userId, int attemptId)
    {
        using var conn = DatabaseInitializer.OpenConnection(_options.DatabasePath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, lesson_id, lesson_text, lesson_level, overall_score, result_json, created_at
            FROM attempts
            WHERE id = $attemptId AND user_id = $userId;
            """;
        cmd.Parameters.AddWithValue("$attemptId", attemptId);
        cmd.Parameters.AddWithValue("$userId", userId);

        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            throw new ApiException(404, "Attempt not found");
        }
        return ReadAttempt(reader);
    }

    public StatsOut GetUserStats(int userId, int limit = 10)
    {
        using var conn = DatabaseInitializer.OpenConnection(_options.DatabasePath);
        using var tx = conn.BeginTransaction();

        int totalAttempts;
        double averageOverall;
        double bestOverall;
        using (var summaryCmd = conn.CreateCommand())
        {
            summaryCmd.Transaction = tx;
            summaryCmd.CommandText = """
                SELECT
                    COUNT(*) AS total_attempts,
                    COALESCE(AVG(overall_score), 0.0) AS average_overall,
                    COALESCE(MAX(overall_score), 0.0) AS best_overall
                FROM attempts
                WHERE user_id = $userId;
                """;
            summaryCmd.Parameters.AddWithValue("$userId", userId);
            using var reader = summaryCmd.ExecuteReader();
            reader.Read();
            totalAttempts = reader.GetInt32(0);
            averageOverall = totalAttempts > 0 ? Math.Round(reader.GetDouble(1), 1, MidpointRounding.AwayFromZero) : 0.0;
            bestOverall = totalAttempts > 0 ? Math.Round(reader.GetDouble(2), 1, MidpointRounding.AwayFromZero) : 0.0;
        }

        double? latestOverall = null;
        using (var latestCmd = conn.CreateCommand())
        {
            latestCmd.Transaction = tx;
            latestCmd.CommandText = """
                SELECT overall_score
                FROM attempts
                WHERE user_id = $userId
                ORDER BY created_at DESC, id DESC
                LIMIT 1;
                """;
            latestCmd.Parameters.AddWithValue("$userId", userId);
            var scalar = latestCmd.ExecuteScalar();
            if (scalar is not null && scalar != DBNull.Value)
            {
                latestOverall = Math.Round(Convert.ToDouble(scalar), 1, MidpointRounding.AwayFromZero);
            }
        }

        var latestTips = new Dictionary<string, string>();
        using (var tipCmd = conn.CreateCommand())
        {
            tipCmd.Transaction = tx;
            tipCmd.CommandText = """
                SELECT ps.ph, ps.tip
                FROM phoneme_scores ps
                JOIN attempts a ON a.id = ps.attempt_id
                WHERE a.user_id = $userId AND ps.tip != ''
                ORDER BY a.created_at DESC, a.id DESC, ps.id DESC;
                """;
            tipCmd.Parameters.AddWithValue("$userId", userId);
            using var reader = tipCmd.ExecuteReader();
            while (reader.Read())
            {
                latestTips.TryAdd(reader.GetString(0), reader.GetString(1));
            }
        }

        var weakPhonemes = new List<PhonemeStatOut>();
        using (var phCmd = conn.CreateCommand())
        {
            phCmd.Transaction = tx;
            phCmd.CommandText = """
                SELECT
                    ps.ph,
                    COUNT(*) AS total_count,
                    SUM(CASE WHEN ps.status = 'bad' THEN 1 ELSE 0 END) AS bad_count,
                    SUM(CASE WHEN ps.status = 'fair' THEN 1 ELSE 0 END) AS fair_count,
                    SUM(CASE WHEN ps.status = 'good' THEN 1 ELSE 0 END) AS good_count,
                    AVG(ps.score) AS avg_score
                FROM phoneme_scores ps
                JOIN attempts a ON a.id = ps.attempt_id
                WHERE a.user_id = $userId
                GROUP BY ps.ph
                HAVING (bad_count + fair_count) > 0;
                """;
            phCmd.Parameters.AddWithValue("$userId", userId);
            using var reader = phCmd.ExecuteReader();
            while (reader.Read())
            {
                var ph = reader.GetString(0);
                var totalCount = reader.GetInt32(1);
                var badCount = reader.GetInt32(2);
                var fairCount = reader.GetInt32(3);
                var goodCount = reader.GetInt32(4);
                var avgScore = Math.Round(reader.GetDouble(5), 1, MidpointRounding.AwayFromZero);
                var mispronounced = badCount + fairCount;
                var errorRate = Math.Round((double)mispronounced / totalCount * 100.0, 1, MidpointRounding.AwayFromZero);

                weakPhonemes.Add(new PhonemeStatOut(
                    ph,
                    totalCount,
                    badCount,
                    fairCount,
                    goodCount,
                    mispronounced,
                    errorRate,
                    avgScore,
                    latestTips.GetValueOrDefault(ph, string.Empty)));
            }
        }

        var sortedWeak = weakPhonemes
            .OrderByDescending(p => p.BadCount)
            .ThenByDescending(p => p.MispronouncedCount)
            .ThenByDescending(p => p.ErrorRate)
            .ThenBy(p => p.AvgScore)
            .ThenBy(p => p.Ph, StringComparer.Ordinal)
            .Take(limit)
            .ToList();

        return new StatsOut(
            totalAttempts,
            averageOverall,
            bestOverall,
            latestOverall,
            sortedWeak);
    }

    private static LessonOut ReadLesson(SqliteDataReader reader)
    {
        return new LessonOut(
            reader.GetInt32(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4));
    }

    private static AttemptOut ReadAttempt(SqliteDataReader reader)
    {
        var parsed = JsonSerializer.Deserialize<ScoringResult>(reader.GetString(5));
        return new AttemptOut(
            reader.GetInt32(0),
            reader.IsDBNull(1) ? null : reader.GetInt32(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetDouble(4),
            parsed?.Words ?? [],
            reader.GetString(6));
    }
}
