using C09.Server.Api;
using Microsoft.Data.Sqlite;

namespace C09.Tests;

public sealed class DatabaseSeedTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public DatabaseSeedTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"c09_db_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test_pronunciation.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void InitializeDatabase_CreatesSchema_EnforcesForeignKeys_AndSeedsAtLeast20Lessons()
    {
        var options = new ApiOptions { DatabasePath = _dbPath };
        DatabaseInitializer.InitializeDatabase(options);

        Assert.True(File.Exists(_dbPath));

        using var conn = DatabaseInitializer.OpenConnection(_dbPath);
        using (var fkCmd = conn.CreateCommand())
        {
            fkCmd.CommandText = "PRAGMA foreign_keys;";
            Assert.Equal(1L, Convert.ToInt64(fkCmd.ExecuteScalar()));
        }

        var tables = new HashSet<string>();
        using (var tableCmd = conn.CreateCommand())
        {
            tableCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table';";
            using var reader = tableCmd.ExecuteReader();
            while (reader.Read())
            {
                tables.Add(reader.GetString(0));
            }
        }
        Assert.Contains("users", tables);
        Assert.Contains("lessons", tables);
        Assert.Contains("attempts", tables);
        Assert.Contains("phoneme_scores", tables);

        var levels = new HashSet<string>();
        var lessonCount = 0;
        using (var lessonCmd = conn.CreateCommand())
        {
            lessonCmd.CommandText = "SELECT text, level FROM lessons;";
            using var reader = lessonCmd.ExecuteReader();
            while (reader.Read())
            {
                lessonCount++;
                Assert.False(string.IsNullOrWhiteSpace(reader.GetString(0)));
                levels.Add(reader.GetString(1));
            }
        }
        Assert.True(lessonCount >= 20, $"Expected >= 20 seeded lessons, got {lessonCount}");
        Assert.Contains("beginner", levels);
        Assert.Contains("intermediate", levels);
        Assert.Contains("advanced", levels);

        using var adminCmd = conn.CreateCommand();
        adminCmd.CommandText = "SELECT password_hash, role FROM users WHERE username = 'admin';";
        using var adminReader = adminCmd.ExecuteReader();
        Assert.True(adminReader.Read());
        var hash = adminReader.GetString(0);
        Assert.Equal("admin", adminReader.GetString(1));
        Assert.NotEqual("Admin12345!", hash);
        Assert.StartsWith("pbkdf2_sha256$", hash);
    }

    [Fact]
    public void InitializeDatabase_IsIdempotent()
    {
        var options = new ApiOptions { DatabasePath = _dbPath };
        DatabaseInitializer.InitializeDatabase(options);
        DatabaseInitializer.InitializeDatabase(options);

        using var conn = DatabaseInitializer.OpenConnection(_dbPath);
        using var lessonCountCmd = conn.CreateCommand();
        lessonCountCmd.CommandText = "SELECT COUNT(*) FROM lessons;";
        var count1 = Convert.ToInt32(lessonCountCmd.ExecuteScalar());

        using var userCountCmd = conn.CreateCommand();
        userCountCmd.CommandText = "SELECT COUNT(*) FROM users;";
        var users1 = Convert.ToInt32(userCountCmd.ExecuteScalar());

        Assert.Equal(24, count1);
        Assert.Equal(1, users1);
    }

    [Fact]
    public void ForeignKeyConstraint_RejectsOrphanAttempt()
    {
        var options = new ApiOptions { DatabasePath = _dbPath };
        DatabaseInitializer.InitializeDatabase(options, seedLessons: false, seedAdmin: false);

        using var conn = DatabaseInitializer.OpenConnection(_dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO attempts (user_id, lesson_id, lesson_text, lesson_level, overall_score, result_json, created_at)
            VALUES (999, NULL, 'hello', 'beginner', 80.0, '{}', '2026-01-01T00:00:00Z');
            """;

        Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());
    }
}
