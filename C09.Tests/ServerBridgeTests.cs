using C09.Server.Api;
using Microsoft.Extensions.DependencyInjection;

namespace C09.Tests;

public sealed class ServerBridgeTests
{
    [Fact]
    public void GetUserAndGetLesson_FollowContract()
    {
        using var factory = new TestServerFactory();
        using var _ = factory.CreateClient();
        var api = factory.Services.GetRequiredService<ApiService>();

        var user = api.RegisterUser(new RegisterRequest
        {
            Username = "hung_test",
            Password = "Password123",
            FullName = "Minh Hung"
        });
        var login = api.AuthenticateUser(new LoginRequest
        {
            Username = "hung_test",
            Password = "Password123"
        });

        var resolved = api.GetUser(login.AccessToken);
        Assert.NotNull(resolved);
        Assert.Equal(user.Id, resolved.Id);
        Assert.Equal("hung_test", resolved.Username);
        Assert.Equal("learner", resolved.Role);

        Assert.Equal(user.Id, api.GetUser($"Bearer {login.AccessToken}")!.Id);
        Assert.Null(api.GetUser("invalid.token.value"));
        Assert.Null(api.GetUser(string.Empty));

        var lesson = api.GetLesson(1);
        Assert.NotNull(lesson);
        Assert.Equal(1, lesson.Id);
        Assert.False(string.IsNullOrWhiteSpace(lesson.Text));
        Assert.Null(api.GetLesson(999_999));
        Assert.Null(api.GetLesson(-1));
    }

    [Fact]
    public void SaveAttempt_PersistsAttemptAndPhonemeRows()
    {
        using var factory = new TestServerFactory();
        using var _ = factory.CreateClient();
        var api = factory.Services.GetRequiredService<ApiService>();

        var user = api.RegisterUser(new RegisterRequest
        {
            Username = "learner_a",
            Password = "Password123"
        });

        var result = new ScoringResult
        {
            Overall = 78,
            Words =
            [
                new WordResult
                {
                    Word = "cat",
                    Score = 80,
                    Phonemes =
                    [
                        new PhonemeResult { Ph = "K", Score = 90, Status = "good", Tip = "" },
                        new PhonemeResult { Ph = "AE", Score = 76, Status = "fair", Tip = "Open jaw wider" },
                        new PhonemeResult { Ph = "T", Score = 55, Status = "bad", Tip = "Release final /t/ clearly" }
                    ]
                }
            ]
        };

        var saved = api.SaveAttempt(user.Id, 1, result);
        Assert.True(saved.Id >= 1);
        Assert.Equal(user.Id, saved.UserId);
        Assert.Equal(1, saved.LessonId);
        Assert.Equal(78, saved.Overall);

        using var conn = DatabaseInitializer.OpenConnection(factory.DbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ph, score, status, tip FROM phoneme_scores WHERE attempt_id = $id ORDER BY id;";
        cmd.Parameters.AddWithValue("$id", saved.Id);

        var rows = new List<(string Ph, double Score, string Status, string Tip)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetDouble(1), reader.GetString(2), reader.GetString(3)));
        }

        Assert.Equal(3, rows.Count);
        Assert.Equal(["K", "AE", "T"], rows.Select(r => r.Ph).ToArray());
        Assert.Equal("bad", rows[2].Status);
        Assert.Equal("Release final /t/ clearly", rows[2].Tip);
    }

    [Fact]
    public void SaveAttempt_RejectsInvalidPayloadOrMissingReferences()
    {
        using var factory = new TestServerFactory();
        using var _ = factory.CreateClient();
        var api = factory.Services.GetRequiredService<ApiService>();

        var user = api.RegisterUser(new RegisterRequest
        {
            Username = "learner_b",
            Password = "Password123"
        });

        var invalidStatus = new ScoringResult
        {
            Overall = 50,
            Words =
            [
                new WordResult
                {
                    Word = "cat",
                    Score = 50,
                    Phonemes = [new PhonemeResult { Ph = "K", Score = 50, Status = "terrible", Tip = "" }]
                }
            ]
        };
        Assert.Throws<ArgumentException>(() => api.SaveAttempt(user.Id, 1, invalidStatus));

        var outOfRange = new ScoringResult { Overall = 120, Words = [] };
        Assert.Throws<ArgumentException>(() => api.SaveAttempt(user.Id, 1, outOfRange));

        var valid = new ScoringResult
        {
            Overall = 85,
            Words =
            [
                new WordResult
                {
                    Word = "cat",
                    Score = 85,
                    Phonemes = [new PhonemeResult { Ph = "K", Score = 85, Status = "good", Tip = "" }]
                }
            ]
        };
        Assert.Throws<ArgumentException>(() => api.SaveAttempt(user.Id, 999_999, valid));
        Assert.Throws<ArgumentException>(() => api.SaveAttempt(999_999, 1, valid));
    }
}
