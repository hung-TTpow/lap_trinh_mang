using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using C09.Server.Api;
using Microsoft.Extensions.DependencyInjection;

namespace C09.Tests;

public sealed class AuthTests
{
    [Fact]
    public async Task Register_HashesPassword_AndForcesLearnerRole()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/register", new
        {
            username = "MinhHung",
            password = "StrongPassword123",
            full_name = "Ngô Phú Minh Hùng",
            role = "admin"
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var doc = await response.Content.ReadFromJsonAsync<JsonDocument>();
        var root = doc!.RootElement;
        Assert.Equal("minhhung", root.GetProperty("username").GetString());
        Assert.Equal("Ngô Phú Minh Hùng", root.GetProperty("full_name").GetString());
        Assert.Equal("learner", root.GetProperty("role").GetString());
        Assert.False(root.TryGetProperty("password", out _));
        Assert.False(root.TryGetProperty("password_hash", out _));

        using var conn = DatabaseInitializer.OpenConnection(factory.DbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT password_hash, role FROM users WHERE username = 'minhhung';";
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read());
        Assert.StartsWith("pbkdf2_sha256$", reader.GetString(0));
        Assert.NotEqual("StrongPassword123", reader.GetString(0));
        Assert.Equal("learner", reader.GetString(1));
    }

    [Fact]
    public async Task Register_RejectsDuplicateUsername_AndInvalidInput()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();

        var first = await client.PostAsJsonAsync("/api/register", new
        {
            username = "learner1",
            password = "Password123"
        });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var duplicate = await client.PostAsJsonAsync("/api/register", new
        {
            username = "LEARNER1",
            password = "Password123"
        });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var shortPw = await client.PostAsJsonAsync("/api/register", new
        {
            username = "learner2",
            password = "123"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, shortPw.StatusCode);

        var badUsername = await client.PostAsJsonAsync("/api/register", new
        {
            username = "a!",
            password = "Password123"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badUsername.StatusCode);
    }

    [Fact]
    public async Task Login_ReturnsBearerToken_AndRejectsInvalidCredentials()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();

        await client.PostAsJsonAsync("/api/register", new
        {
            username = "alice",
            password = "SecretPass99"
        });

        var ok = await client.PostAsJsonAsync("/api/login", new
        {
            username = "Alice",
            password = "SecretPass99"
        });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        using var doc = await ok.Content.ReadFromJsonAsync<JsonDocument>();
        var root = doc!.RootElement;
        var token = root.GetProperty("access_token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));
        Assert.Equal("bearer", root.GetProperty("token_type").GetString());
        Assert.Equal("alice", root.GetProperty("user").GetProperty("username").GetString());
        Assert.Equal("learner", root.GetProperty("user").GetProperty("role").GetString());

        var wrongPw = await client.PostAsJsonAsync("/api/login", new
        {
            username = "alice",
            password = "WrongPassword"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPw.StatusCode);

        var missingUser = await client.PostAsJsonAsync("/api/login", new
        {
            username = "nobody",
            password = "SecretPass99"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, missingUser.StatusCode);
    }

    [Fact]
    public async Task TamperedExpiredAndMalformedTokens_AreRejected()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();

        await client.PostAsJsonAsync("/api/register", new
        {
            username = "bob",
            password = "SecretPass99"
        });
        var loginResp = await client.PostAsJsonAsync("/api/login", new
        {
            username = "bob",
            password = "SecretPass99"
        });
        using var loginDoc = await loginResp.Content.ReadFromJsonAsync<JsonDocument>();
        var validToken = loginDoc!.RootElement.GetProperty("access_token").GetString()!;
        var tamperedToken = validToken[..^4] + "AAAA";

        var noAuth = await client.PostAsJsonAsync("/api/lessons", new { text = "Hi", level = "beginner" });
        Assert.Equal(HttpStatusCode.Unauthorized, noAuth.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tamperedToken);
        var badAuth = await client.PostAsJsonAsync("/api/lessons", new { text = "Hi", level = "beginner" });
        Assert.Equal(HttpStatusCode.Unauthorized, badAuth.StatusCode);

        var options = factory.Services.GetRequiredService<ApiOptions>();
        var expiredToken = SecurityService.CreateAccessToken(1, "admin", "admin", options, ttlSecondsOverride: -10);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", expiredToken);
        var expiredAuth = await client.PostAsJsonAsync("/api/lessons", new { text = "Hi", level = "beginner" });
        Assert.Equal(HttpStatusCode.Unauthorized, expiredAuth.StatusCode);

        var api = factory.Services.GetRequiredService<ApiService>();
        Assert.Null(SecurityService.DecodeAccessToken("xin_chào_thế_giới.b.c", options));
        Assert.Null(api.GetUser("xin_chào_thế_giới.b.c"));

        // Non-JSON Content-Type returns 422 instead of 500
        using var nonJsonReq = new HttpRequestMessage(HttpMethod.Post, "/api/login")
        {
            Content = new StringContent("not json", System.Text.Encoding.UTF8, "text/plain")
        };
        var nonJsonResp = await client.SendAsync(nonJsonReq);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nonJsonResp.StatusCode);
    }
}
