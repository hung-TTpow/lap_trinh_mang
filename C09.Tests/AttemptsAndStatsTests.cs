using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using C09.Server.Api;
using Microsoft.Extensions.DependencyInjection;

namespace C09.Tests;

public sealed class AttemptsAndStatsTests
{
    private static async Task<(int UserId, string Token)> RegisterAndLoginAsync(
        HttpClient client,
        string username,
        string password)
    {
        var reg = await client.PostAsJsonAsync("/api/register", new { username, password });
        Assert.Equal(HttpStatusCode.Created, reg.StatusCode);
        using var regDoc = await reg.Content.ReadFromJsonAsync<JsonDocument>();
        var userId = regDoc!.RootElement.GetProperty("id").GetInt32();

        var login = await client.PostAsJsonAsync("/api/login", new { username, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var loginDoc = await login.Content.ReadFromJsonAsync<JsonDocument>();
        var token = loginDoc!.RootElement.GetProperty("access_token").GetString()!;

        return (userId, token);
    }

    [Fact]
    public async Task AttemptsAndStats_RequireAuthentication()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/attempts")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/attempts/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/stats")).StatusCode);
    }

    [Fact]
    public async Task Users_CannotViewAnotherUsersAttemptsOrStats()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();
        var api = factory.Services.GetRequiredService<ApiService>();

        var (userAId, tokenA) = await RegisterAndLoginAsync(client, "user_a", "Password123");
        var (userBId, tokenB) = await RegisterAndLoginAsync(client, "user_b", "Password123");

        var attemptA = api.SaveAttempt(userAId, 1, new ScoringResult
        {
            Overall = 62,
            Words =
            [
                new WordResult
                {
                    Word = "think",
                    Score = 62,
                    Phonemes =
                    [
                        new PhonemeResult { Ph = "TH", Score = 40, Status = "bad", Tip = "Place tongue between teeth" },
                        new PhonemeResult { Ph = "NG", Score = 84, Status = "good", Tip = "" }
                    ]
                }
            ]
        });

        var attemptB = api.SaveAttempt(userBId, 2, new ScoringResult
        {
            Overall = 94,
            Words =
            [
                new WordResult
                {
                    Word = "morning",
                    Score = 94,
                    Phonemes = [new PhonemeResult { Ph = "M", Score = 95, Status = "good", Tip = "" }]
                }
            ]
        });

        // User A attempts query ignores ?user_id=userBId
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        var listAResp = await client.GetAsync($"/api/attempts?user_id={userBId}");
        Assert.Equal(HttpStatusCode.OK, listAResp.StatusCode);
        using var listADoc = await listAResp.Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(1, listADoc!.RootElement.GetArrayLength());
        Assert.Equal(attemptA.Id, listADoc.RootElement[0].GetProperty("id").GetInt32());

        // Cross-user direct lookup returns 404
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/attempts/{attemptB.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/attempts/{attemptA.Id}")).StatusCode);

        // Admin also cannot read User A's personal history
        var adminLogin = await client.PostAsJsonAsync("/api/login", new { username = "admin", password = "AdminPass123!" });
        using var adminDoc = await adminLogin.Content.ReadFromJsonAsync<JsonDocument>();
        var adminToken = adminDoc!.RootElement.GetProperty("access_token").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        using var adminAttempts = await (await client.GetAsync("/api/attempts")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(0, adminAttempts!.RootElement.GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/attempts/{attemptA.Id}")).StatusCode);

        // Stats isolated per user
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        using var statsA = await (await client.GetAsync("/api/stats")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(1, statsA!.RootElement.GetProperty("total_attempts").GetInt32());
        Assert.Equal(62.0, statsA.RootElement.GetProperty("average_overall").GetDouble());
        Assert.Equal(1, statsA.RootElement.GetProperty("weak_phonemes").GetArrayLength());
        Assert.Equal("TH", statsA.RootElement.GetProperty("weak_phonemes")[0].GetProperty("ph").GetString());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
        using var statsB = await (await client.GetAsync("/api/stats")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(1, statsB!.RootElement.GetProperty("total_attempts").GetInt32());
        Assert.Equal(94.0, statsB.RootElement.GetProperty("average_overall").GetDouble());
        Assert.Equal(0, statsB.RootElement.GetProperty("weak_phonemes").GetArrayLength());
    }

    [Fact]
    public async Task Stats_RanksMispronouncedPhonemesAccurately()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();
        var api = factory.Services.GetRequiredService<ApiService>();

        var (userId, token) = await RegisterAndLoginAsync(client, "stats_user", "Password123");

        api.SaveAttempt(userId, 1, new ScoringResult
        {
            Overall = 70,
            Words =
            [
                new WordResult
                {
                    Word = "think",
                    Score = 70,
                    Phonemes =
                    [
                        new PhonemeResult { Ph = "TH", Score = 35, Status = "bad", Tip = "Old TH tip" },
                        new PhonemeResult { Ph = "S", Score = 75, Status = "fair", Tip = "Soften hiss" },
                        new PhonemeResult { Ph = "K", Score = 95, Status = "good", Tip = "" }
                    ]
                }
            ]
        });

        api.SaveAttempt(userId, 2, new ScoringResult
        {
            Overall = 76,
            Words =
            [
                new WordResult
                {
                    Word = "three",
                    Score = 76,
                    Phonemes =
                    [
                        new PhonemeResult { Ph = "TH", Score = 45, Status = "bad", Tip = "Latest TH tip" },
                        new PhonemeResult { Ph = "R", Score = 88, Status = "good", Tip = "" }
                    ]
                }
            ]
        });

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var resp = await client.GetAsync("/api/stats");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>();
        var root = doc!.RootElement;
        Assert.Equal(2, root.GetProperty("total_attempts").GetInt32());
        Assert.Equal(73.0, root.GetProperty("average_overall").GetDouble());
        Assert.Equal(76.0, root.GetProperty("best_overall").GetDouble());
        Assert.Equal(76.0, root.GetProperty("latest_overall").GetDouble());

        var weak = root.GetProperty("weak_phonemes");
        Assert.Equal(2, weak.GetArrayLength());
        Assert.Equal("TH", weak[0].GetProperty("ph").GetString());
        Assert.Equal("S", weak[1].GetProperty("ph").GetString());

        var th = weak[0];
        Assert.Equal(2, th.GetProperty("total_count").GetInt32());
        Assert.Equal(2, th.GetProperty("bad_count").GetInt32());
        Assert.Equal(0, th.GetProperty("fair_count").GetInt32());
        Assert.Equal(0, th.GetProperty("good_count").GetInt32());
        Assert.Equal(2, th.GetProperty("mispronounced_count").GetInt32());
        Assert.Equal(100.0, th.GetProperty("error_rate").GetDouble());
        Assert.Equal(40.0, th.GetProperty("avg_score").GetDouble());
        Assert.Equal("Latest TH tip", th.GetProperty("latest_tip").GetString());
    }

    [Fact]
    public async Task DeletingLesson_PreservesAttemptHistory_AndSupportsEmptyFilterPagination()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();
        var api = factory.Services.GetRequiredService<ApiService>();

        var (userId, userToken) = await RegisterAndLoginAsync(client, "history_keep", "Password123");

        // Empty initial state
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", userToken);
        using var emptyStats = await (await client.GetAsync("/api/stats")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(0, emptyStats!.RootElement.GetProperty("total_attempts").GetInt32());
        Assert.Equal(JsonValueKind.Null, emptyStats.RootElement.GetProperty("latest_overall").ValueKind);

        var adminLogin = await client.PostAsJsonAsync("/api/login", new { username = "admin", password = "AdminPass123!" });
        using var adminDoc = await adminLogin.Content.ReadFromJsonAsync<JsonDocument>();
        var adminToken = adminDoc!.RootElement.GetProperty("access_token").GetString()!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        var createdResp = await client.PostAsJsonAsync("/api/lessons", new
        {
            text = "Temporary lesson sentence.",
            level = "beginner"
        });
        using var createdDoc = await createdResp.Content.ReadFromJsonAsync<JsonDocument>();
        var tempLessonId = createdDoc!.RootElement.GetProperty("id").GetInt32();

        var first = api.SaveAttempt(userId, tempLessonId, new ScoringResult { Overall = 88, Words = [] });
        var second = api.SaveAttempt(userId, 1, new ScoringResult { Overall = 92, Words = [] });

        var delResp = await client.DeleteAsync($"/api/lessons/{tempLessonId}");
        Assert.Equal(HttpStatusCode.OK, delResp.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", userToken);
        using var allAttempts = await (await client.GetAsync("/api/attempts")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(2, allAttempts!.RootElement.GetArrayLength());

        var preserved = allAttempts.RootElement[1];
        Assert.Equal(first.Id, preserved.GetProperty("id").GetInt32());
        Assert.Equal(JsonValueKind.Null, preserved.GetProperty("lesson_id").ValueKind);
        Assert.Equal("Temporary lesson sentence.", preserved.GetProperty("lesson_text").GetString());
        Assert.Equal("beginner", preserved.GetProperty("lesson_level").GetString());

        using var filtered = await (await client.GetAsync("/api/attempts?lesson_id=1")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(1, filtered!.RootElement.GetArrayLength());
        Assert.Equal(second.Id, filtered.RootElement[0].GetProperty("id").GetInt32());

        using var paged = await (await client.GetAsync("/api/attempts?limit=1&offset=1")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(1, paged!.RootElement.GetArrayLength());
        Assert.Equal(first.Id, paged.RootElement[0].GetProperty("id").GetInt32());
    }
}
