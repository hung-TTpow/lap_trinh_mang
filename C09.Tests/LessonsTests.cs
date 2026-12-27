using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace C09.Tests;

public sealed class LessonsTests
{
    private static async Task<string> LoginTokenAsync(HttpClient client, string username, string password)
    {
        var resp = await client.PostAsJsonAsync("/api/login", new { username, password });
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>();
        return doc!.RootElement.GetProperty("access_token").GetString()!;
    }

    [Fact]
    public async Task ListLessons_ReturnsSeededLessons_AndFiltersByLevel()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();

        var resp = await client.GetAsync("/api/lessons");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        using var allDoc = await resp.Content.ReadFromJsonAsync<JsonDocument>();
        var items = allDoc!.RootElement;
        Assert.True(items.GetArrayLength() >= 20);
        Assert.True(items[0].TryGetProperty("id", out _));
        Assert.True(items[0].TryGetProperty("text", out _));
        Assert.True(items[0].TryGetProperty("level", out _));

        var begResp = await client.GetAsync("/api/lessons?level=beginner");
        Assert.Equal(HttpStatusCode.OK, begResp.StatusCode);
        using var begDoc = await begResp.Content.ReadFromJsonAsync<JsonDocument>();
        Assert.True(begDoc!.RootElement.GetArrayLength() > 0);
        foreach (var item in begDoc.RootElement.EnumerateArray())
        {
            Assert.Equal("beginner", item.GetProperty("level").GetString());
        }
    }

    [Fact]
    public async Task GetLessonDetail_ReturnsLesson_Or404()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();

        var detail = await client.GetAsync("/api/lessons/1");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var doc = await detail.Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(1, doc!.RootElement.GetProperty("id").GetInt32());

        var missing = await client.GetAsync("/api/lessons/999999");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Learner_CannotCreateUpdateOrDeleteLessons()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();

        await client.PostAsJsonAsync("/api/register", new { username = "student1", password = "Password123" });
        var token = await LoginTokenAsync(client, "student1", "Password123");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var createResp = await client.PostAsJsonAsync("/api/lessons", new { text = "Blocked", level = "beginner" });
        Assert.Equal(HttpStatusCode.Forbidden, createResp.StatusCode);

        var putResp = await client.PutAsJsonAsync("/api/lessons/1", new { text = "Blocked" });
        Assert.Equal(HttpStatusCode.Forbidden, putResp.StatusCode);

        var delResp = await client.DeleteAsync("/api/lessons/1");
        Assert.Equal(HttpStatusCode.Forbidden, delResp.StatusCode);
    }

    [Fact]
    public async Task Admin_CanCreateUpdateDeleteLessons_WithValidation()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();

        var adminToken = await LoginTokenAsync(client, "admin", "AdminPass123!");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var created = await client.PostAsJsonAsync("/api/lessons", new
        {
            text = "  Three   free throws  ",
            level = "intermediate"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdDoc = await created.Content.ReadFromJsonAsync<JsonDocument>();
        var lessonId = createdDoc!.RootElement.GetProperty("id").GetInt32();
        Assert.Equal("Three free throws", createdDoc.RootElement.GetProperty("text").GetString());
        Assert.Equal("intermediate", createdDoc.RootElement.GetProperty("level").GetString());

        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await client.PostAsJsonAsync("/api/lessons", new { text = "   ", level = "beginner" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await client.PostAsJsonAsync("/api/lessons", new { text = "Valid", level = "expert" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await client.PutAsJsonAsync($"/api/lessons/{lessonId}", new { })).StatusCode);

        var updated = await client.PutAsJsonAsync($"/api/lessons/{lessonId}", new
        {
            text = "Thirty-three free throws",
            level = "advanced"
        });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        using var updatedDoc = await updated.Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal("Thirty-three free throws", updatedDoc!.RootElement.GetProperty("text").GetString());
        Assert.Equal("advanced", updatedDoc.RootElement.GetProperty("level").GetString());

        var deleted = await client.DeleteAsync($"/api/lessons/{lessonId}");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/lessons/{lessonId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/lessons/{lessonId}")).StatusCode);
    }
}
