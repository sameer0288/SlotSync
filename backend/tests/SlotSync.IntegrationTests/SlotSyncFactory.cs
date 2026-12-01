using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SlotSync.Application.Auth;
using SlotSync.Application.Common;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Enums;
using SlotSync.Infrastructure.Persistence;

namespace SlotSync.IntegrationTests;

/// <summary>
/// Boots the REAL API (Program.cs, middleware, auth, controllers) in memory. Only the database is swapped:
/// a throw-away SQLite file per test class instead of SQL Server, so tests need no server and run in CI.
/// A file (not :memory:) so parallel requests use separate connections, which the concurrency test needs.
/// </summary>
public class SlotSyncFactory : WebApplicationFactory<Program>
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"slotsync-test-{Guid.NewGuid():N}.db");
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Jwt:Key", "integration-test-signing-key-0123456789abcdef");
        builder.UseSetting("Database:Seed", "false");
        builder.UseSetting("BackgroundJobs:Enabled", "false");
        builder.UseSetting("RateLimiting:AuthPerMinute", "10000");
        builder.UseSetting("RateLimiting:WritesPerMinute", "10000");
        builder.UseSetting("Calendar:WebhookSecret", "test-secret");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll(typeof(IDbContextOptionsConfiguration<AppDbContext>));
            services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={_dbPath};Default Timeout=30"));
        });
    }

    public async Task<HttpClient> ClientAsAsync(UserRole role)
    {
        var email = $"{role.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}@test.dev";
        const string password = "Password123!";
        if (role == UserRole.Admin)
        {
            // Nobody can register as Admin through the API, so insert one directly.
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Users.Add(new User { FullName = "Test Admin", Email = email, Role = UserRole.Admin,
                PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(password) });
            await db.SaveChangesAsync();
        }
        else
        {
            var reg = await CreateClient().PostAsJsonAsync("/api/auth/register", new RegisterRequest("Test User", email, password, role == UserRole.Host));
            reg.EnsureSuccessStatusCode();
        }

        var login = await CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));
        login.EnsureSuccessStatusCode();
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    public async Task<int> SeedCityAndCategoryAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var city = await db.Cities.FirstOrDefaultAsync() ?? db.Cities.Add(new City { Name = "Pune", Country = "India" }).Entity;
        if (!await db.ResourceCategories.AnyAsync()) db.ResourceCategories.Add(new ResourceCategory { Name = "Meeting Room" });
        await db.SaveChangesAsync();
        return city.Id;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { File.Delete(_dbPath); } catch (IOException) { /* best effort temp cleanup */ }
    }
}
