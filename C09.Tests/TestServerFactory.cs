using C09.Server.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace C09.Tests;

public sealed class TestServerFactory : WebApplicationFactory<Program>
{
    private readonly string _tempDir;
    private readonly Action<IServiceCollection>? _configureExtraServices;
    public string DbPath { get; }
    public string JwtSecret { get; } = "test-secret-key-for-c09-integration-tests-32bytes";

    public TestServerFactory(Action<IServiceCollection>? configureExtraServices = null)
    {
        _configureExtraServices = configureExtraServices;
        _tempDir = Path.Combine(Path.GetTempPath(), $"c09_api_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        DbPath = Path.Combine(_tempDir, "test_pronunciation.db");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("DatabasePath", DbPath);
        builder.UseSetting("JwtSecret", JwtSecret);
        builder.UseSetting("AdminUsername", "admin");
        builder.UseSetting("AdminPassword", "AdminPass123!");

        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DatabasePath"] = DbPath,
                ["JwtSecret"] = JwtSecret,
                ["AdminUsername"] = "admin",
                ["AdminPassword"] = "AdminPass123!"
            });
        });

        builder.ConfigureServices(services =>
        {
            // Ensure ApiOptions uses the isolated test database & secret even if process env vars exist
            services.AddSingleton(new ApiOptions
            {
                DatabasePath = DbPath,
                JwtSecret = JwtSecret,
                TokenTtlSeconds = 86_400,
                AdminUsername = "admin",
                AdminPassword = "AdminPass123!",
                AdminFullName = "System Administrator"
            });

            _configureExtraServices?.Invoke(services);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
    }
}
