namespace C09.Server.Api;

/// <summary>
/// Configuration settings and shared domain constants for the C09 REST API and SQLite store.
/// </summary>
public sealed class ApiOptions
{
    public static readonly string[] ValidLevels = ["beginner", "intermediate", "advanced"];
    public static readonly string[] ValidRoles = ["learner", "admin"];
    public static readonly string[] ValidPhonemeStatuses = ["good", "fair", "bad"];

    public string DatabasePath { get; set; } = Path.Combine("data", "pronunciation.db");
    public string JwtSecret { get; set; } = "dev-insecure-secret-change-in-production";
    public int TokenTtlSeconds { get; set; } = 86_400;
    public string AdminUsername { get; set; } = "admin";
    public string AdminPassword { get; set; } = "Admin12345!";
    public string AdminFullName { get; set; } = "System Administrator";

    public static ApiOptions FromConfiguration(IConfiguration configuration, string contentRootPath)
    {
        var rawDbPath = ReadSetting(configuration, "DatabasePath", "DATABASE_PATH")
            ?? Path.Combine("data", "pronunciation.db");

        var resolvedDbPath = Path.IsPathRooted(rawDbPath)
            ? rawDbPath
            : Path.GetFullPath(Path.Combine(contentRootPath, rawDbPath));

        var rawSecret = ReadSetting(configuration, "JwtSecret", "JWT_SECRET");
        string jwtSecret;
        if (rawSecret is null)
        {
            jwtSecret = "dev-insecure-secret-change-in-production";
        }
        else if (string.IsNullOrWhiteSpace(rawSecret))
        {
            throw new InvalidOperationException("JWT_SECRET must not be empty when set.");
        }
        else
        {
            jwtSecret = rawSecret.Trim();
        }

        var ttl = 86_400;
        var rawTtl = ReadSetting(configuration, "TokenTtlSeconds", "TOKEN_TTL_SECONDS");
        if (int.TryParse(rawTtl, out var parsedTtl) && parsedTtl > 0)
        {
            ttl = parsedTtl;
        }

        var adminUsername = (ReadSetting(configuration, "AdminUsername", "ADMIN_USERNAME")
            ?? "admin").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(adminUsername))
        {
            adminUsername = "admin";
        }

        var adminPassword = ReadSetting(configuration, "AdminPassword", "ADMIN_PASSWORD")
            ?? "Admin12345!";
        if (string.IsNullOrWhiteSpace(adminPassword))
        {
            throw new InvalidOperationException("ADMIN_PASSWORD must not be blank.");
        }

        var adminFullName = (ReadSetting(configuration, "AdminFullName", "ADMIN_FULL_NAME")
            ?? "System Administrator").Trim();
        if (string.IsNullOrEmpty(adminFullName))
        {
            adminFullName = "System Administrator";
        }

        return new ApiOptions
        {
            DatabasePath = resolvedDbPath,
            JwtSecret = jwtSecret,
            TokenTtlSeconds = ttl,
            AdminUsername = adminUsername,
            AdminPassword = adminPassword,
            AdminFullName = adminFullName
        };
    }

    public string GetValidatedJwtSecret()
    {
        if (string.IsNullOrWhiteSpace(JwtSecret))
        {
            throw new InvalidOperationException("JwtSecret must not be empty.");
        }
        return JwtSecret;
    }

    private static string? ReadSetting(IConfiguration configuration, string configKey, string envKey) =>
        configuration[configKey] ?? Environment.GetEnvironmentVariable(envKey);
}
