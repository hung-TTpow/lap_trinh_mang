using System.Text.Json;

namespace C09.Server.Api;

/// <summary>
/// Registers C09 REST API services, initializes SQLite, and maps /api/* endpoints.
/// </summary>
public static class ApiEndpoints
{
    public static IServiceCollection AddC09Api(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton(sp =>
        {
            var env = sp.GetRequiredService<IHostEnvironment>();
            return ApiOptions.FromConfiguration(configuration, env.ContentRootPath);
        });
        services.AddSingleton<ApiService>();
        return services;
    }

    public static WebApplication InitializeC09Database(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<ApiOptions>();
        DatabaseInitializer.InitializeDatabase(options);
        return app;
    }

    public static IEndpointRouteBuilder MapC09ApiEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api");

        group.MapPost("/register", (HttpRequest request, ApiService api) =>
            ExecuteAsync(async () =>
            {
                var body = await ReadJsonBodyAsync<RegisterRequest>(request);
                var created = api.RegisterUser(body);
                return Results.Json(created, statusCode: StatusCodes.Status201Created);
            }));

        group.MapPost("/login", (HttpRequest request, ApiService api) =>
            ExecuteAsync(async () =>
            {
                var body = await ReadJsonBodyAsync<LoginRequest>(request);
                return Results.Ok(api.AuthenticateUser(body));
            }));

        group.MapGet("/lessons", (
            string? level,
            int? limit,
            int? offset,
            ApiService api) =>
        {
            var effectiveLimit = limit ?? 100;
            var effectiveOffset = offset ?? 0;
            if (effectiveLimit is < 1 or > 500 || effectiveOffset < 0)
            {
                return Error(422, "Invalid pagination parameters");
            }
            return Execute(() => Results.Ok(api.ListLessons(level, effectiveLimit, effectiveOffset)));
        });

        group.MapGet("/lessons/{lessonId:int}", (int lessonId, ApiService api) =>
        {
            var lesson = api.GetLesson(lessonId);
            return lesson is null
                ? Error(404, "Lesson not found")
                : Results.Ok(lesson);
        });

        group.MapPost("/lessons", (HttpRequest request, ApiService api) =>
            ExecuteAsync(async () =>
            {
                var (admin, authError) = RequireAdmin(request, api);
                if (authError is not null)
                {
                    return authError;
                }

                var body = await ReadJsonBodyAsync<LessonCreateRequest>(request);
                var created = api.CreateLesson(body, admin!.Id);
                return Results.Created($"/api/lessons/{created.Id}", created);
            }));

        group.MapPut("/lessons/{lessonId:int}", (int lessonId, HttpRequest request, ApiService api) =>
            ExecuteAsync(async () =>
            {
                var (_, authError) = RequireAdmin(request, api);
                if (authError is not null)
                {
                    return authError;
                }

                var body = await ReadJsonBodyAsync<LessonUpdateRequest>(request);
                return Results.Ok(api.UpdateLesson(lessonId, body));
            }));

        group.MapDelete("/lessons/{lessonId:int}", (int lessonId, HttpRequest request, ApiService api) =>
        {
            var (_, authError) = RequireAdmin(request, api);
            if (authError is not null)
            {
                return authError;
            }

            return Execute(() => Results.Ok(api.DeleteLesson(lessonId)));
        });

        group.MapGet("/attempts", (
            HttpRequest request,
            int? lesson_id,
            int? limit,
            int? offset,
            ApiService api) =>
        {
            var (user, authError) = RequireUser(request, api);
            if (authError is not null)
            {
                return authError;
            }

            var effectiveLimit = limit ?? 20;
            var effectiveOffset = offset ?? 0;
            if ((lesson_id.HasValue && lesson_id.Value < 1) ||
                effectiveLimit is < 1 or > 200 ||
                effectiveOffset < 0)
            {
                return Error(422, "Invalid query parameters");
            }

            return Execute(() => Results.Ok(
                api.ListUserAttempts(user!.Id, lesson_id, effectiveLimit, effectiveOffset)));
        });

        group.MapGet("/attempts/{attemptId:int}", (int attemptId, HttpRequest request, ApiService api) =>
        {
            var (user, authError) = RequireUser(request, api);
            if (authError is not null)
            {
                return authError;
            }

            return Execute(() => Results.Ok(api.GetUserAttempt(user!.Id, attemptId)));
        });

        group.MapGet("/stats", (HttpRequest request, int? limit, ApiService api) =>
        {
            var (user, authError) = RequireUser(request, api);
            if (authError is not null)
            {
                return authError;
            }

            var effectiveLimit = limit ?? 10;
            if (effectiveLimit is < 1 or > 100)
            {
                return Error(422, "Invalid limit parameter");
            }

            return Execute(() => Results.Ok(api.GetUserStats(user!.Id, effectiveLimit)));
        });

        return endpoints;
    }

    private static (UserPublic? User, IResult? ErrorResult) RequireUser(HttpRequest request, ApiService api)
    {
        if (!request.Headers.TryGetValue("Authorization", out var headerValues))
        {
            return (null, Error(401, "Missing or invalid authorization token"));
        }

        var header = headerValues.ToString().Trim();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return (null, Error(401, "Missing or invalid authorization token"));
        }

        var token = header[7..].Trim();
        var user = api.GetUser(token);
        if (user is null)
        {
            return (null, Error(401, "Invalid or expired token"));
        }

        return (user, null);
    }

    private static (UserPublic? User, IResult? ErrorResult) RequireAdmin(HttpRequest request, ApiService api)
    {
        var (user, error) = RequireUser(request, api);
        if (error is not null)
        {
            return (null, error);
        }

        if (!string.Equals(user!.Role, "admin", StringComparison.Ordinal))
        {
            return (null, Error(403, "Administrator privileges required"));
        }

        return (user, null);
    }

    private static async Task<T> ReadJsonBodyAsync<T>(HttpRequest request) where T : class
    {
        try
        {
            var model = await request.ReadFromJsonAsync<T>();
            if (model is null)
            {
                throw new ApiException(422, "Request body must be valid JSON");
            }
            return model;
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException or InvalidOperationException)
        {
            throw new ApiException(422, "Malformed JSON payload or unsupported Content-Type");
        }
    }

    private static IResult Execute(Func<IResult> action)
    {
        try
        {
            return action();
        }
        catch (ApiException ex)
        {
            return Error(ex.StatusCode, ex.Detail);
        }
    }

    private static async Task<IResult> ExecuteAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (ApiException ex)
        {
            return Error(ex.StatusCode, ex.Detail);
        }
    }

    private static IResult Error(int statusCode, string detail) =>
        Results.Json(new { detail }, statusCode: statusCode);
}
