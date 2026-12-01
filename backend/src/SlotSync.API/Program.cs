using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using SlotSync.API.Infrastructure;
using SlotSync.Application;
using SlotSync.Application.Common;
using SlotSync.Infrastructure;
using SlotSync.Infrastructure.Auth;
using SlotSync.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

// ---------- Logging: structured JSON in production, readable text in development ----------
builder.Logging.ClearProviders();
if (builder.Environment.IsDevelopment()) builder.Logging.AddSimpleConsole(o => { o.IncludeScopes = true; o.SingleLine = true; });
else builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);

// ---------- Dependency injection (the "container") ----------
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter())); // "Confirmed" not 1
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddOpenApi(o => o.AddDocumentTransformer<BearerSecurityTransformer>());

// ---------- Authentication: validate the JWT on every request ----------
var jwt = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false; // keep claim names as written ("sub", "role") instead of long XML URIs
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = TokenService.SigningKey(jwt.Key),
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "name",
            RoleClaimType = "role",
        };
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.HostOrAdmin, p => p.RequireRole("Host", "Admin"))
    .AddPolicy(Policies.Admin, p => p.RequireRole("Admin"));

// ---------- CORS: only our frontend origins may call the API from a browser ----------
var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()));

// ---------- Rate limiting: slow down password guessing and booking spam ----------
var authLimit = builder.Configuration.GetValue("RateLimiting:AuthPerMinute", 10);
var writeLimit = builder.Configuration.GetValue("RateLimiting:WritesPerMinute", 30);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = authLimit, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("writes", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirst("sub")?.Value ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = writeLimit, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

// ---------- Database: migrate + seed on startup (dev/demo convenience) ----------
if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (db.Database.IsSqlServer()) await db.Database.MigrateAsync();
    else await db.Database.EnsureCreatedAsync();
    if (app.Configuration.GetValue("Database:Seed", false))
        await DataSeeder.SeedAsync(db, scope.ServiceProvider.GetRequiredService<IPasswordHasher>(),
            TimeProvider.System.GetUtcNow().UtcDateTime, app.Logger);
}

// ---------- Middleware pipeline: order matters, each request flows top to bottom ----------
app.UseMiddleware<CorrelationIdMiddleware>(); // 1. tag every log line with a request id
app.UseExceptionHandler();                    // 2. turn exceptions into ProblemDetails JSON
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment()) app.UseHsts();

app.MapOpenApi();                             // /openapi/v1.json
app.UseSwaggerUI(o => { o.SwaggerEndpoint("/openapi/v1.json", "SlotSync API v1"); o.RoutePrefix = "swagger"; });

app.UseCors();
app.UseAuthentication();                      // 3. who are you? (reads JWT -> HttpContext.User)
app.UseAuthorization();                       // 4. are you allowed? ([Authorize] attributes)
app.UseRateLimiter();

app.MapControllers();
// Liveness/readiness probe for Docker/Kubernetes: 200 if the database answers, else 503.
app.MapGet("/health", async (AppDbContext db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "Healthy" }) : Results.StatusCode(503));

app.Run();

public partial class Program; // lets WebApplicationFactory<Program> in the integration tests find this class
