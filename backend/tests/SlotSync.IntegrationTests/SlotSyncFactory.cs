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
using SlotSync.Domain.Access;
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

    // Legacy shorthand used by the workspace tests: Member / Host register through the API, Admin = Super Admin.
    public async Task<HttpClient> ClientAsAsync(UserRole role) => role switch
    {
        UserRole.Member => (await RegisterAsync(isHost: false)).Client,
        UserRole.Host => (await RegisterAsync(isHost: true)).Client,
        _ => (await ClientWithRoleAsync(SystemRoles.SuperAdmin)).Client,
    };

    // Staff roles can't self-register, so the user is inserted directly with that role.
    public async Task<(HttpClient Client, Guid UserId)> ClientWithRoleAsync(params string[] roleNames)
    {
        var email = $"u-{Guid.NewGuid():N}@test.dev";
        Guid id;
        using (var scope = Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var roleIds = await db.Roles.Where(r => roleNames.Contains(r.Name)).Select(r => r.Id).ToListAsync();
            var user = new User
            {
                FullName = $"Test {string.Join("+", roleNames)}", Email = email, CreatedAtUtc = DateTime.UtcNow,
                PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(Password),
                Roles = roleIds.Select(r => new UserRoleAssignment { RoleId = r }).ToList(),
            };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            id = user.Id;
        }
        return (await LoginAsync(email), id);
    }

    public async Task<(HttpClient Client, string Email)> RegisterAsync(bool isHost)
    {
        var email = $"u-{Guid.NewGuid():N}@test.dev";
        var reg = await CreateClient().PostAsJsonAsync("/api/auth/register", new RegisterRequest("Test User", email, Password, isHost));
        reg.EnsureSuccessStatusCode();
        return (await LoginAsync(email), email);
    }

    private const string Password = "Password123!";

    private async Task<HttpClient> LoginAsync(string email)
    {
        var login = await CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest(email, Password));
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
