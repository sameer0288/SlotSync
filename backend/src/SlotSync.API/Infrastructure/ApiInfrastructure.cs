using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Options;
using SlotSync.Application.Access;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using SlotSync.Application.Common;
using SlotSync.Domain.Enums;
using SlotSync.Domain.Exceptions;

namespace SlotSync.API.Infrastructure;

/// <summary>
/// [RequirePermission(Permissions.InventoryAdjust)] — passes if the caller holds ANY of the listed permissions.
/// Becomes a policy named "perm:inventory.adjust|..." built on demand by PermissionPolicyProvider.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequirePermissionAttribute(params string[] anyOf)
    : AuthorizeAttribute(PermissionPolicyProvider.Prefix + string.Join('|', anyOf));

public sealed record PermissionRequirement(string[] AnyOf) : IAuthorizationRequirement;

public sealed class PermissionPolicyProvider(IOptions<AuthorizationOptions> options) : DefaultAuthorizationPolicyProvider(options)
{
    public const string Prefix = "perm:";

    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName) =>
        policyName.StartsWith(Prefix, StringComparison.Ordinal)
            ? new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .AddRequirements(new PermissionRequirement(policyName[Prefix.Length..].Split('|')))
                .Build()
            : await base.GetPolicyAsync(policyName);
}

public sealed class PermissionHandler(IHttpContextAccessor accessor) : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (accessor.HttpContext?.Items[AccessMiddleware.ItemKey] is UserAccess access && requirement.AnyOf.Any(access.Permissions.Contains))
            context.Succeed(requirement);
        return Task.CompletedTask; // not succeeding = 403 for an authenticated user
    }
}

/// <summary>
/// Runs after authentication: turns the JWT's user id into roles + permissions (cached 60 s) for this request.
/// A valid token for a deleted or deactivated user is rejected here with 401.
/// </summary>
public sealed class AccessMiddleware(RequestDelegate next)
{
    public const string ItemKey = "slotsync.access";

    public async Task InvokeAsync(HttpContext context, AccessService access, IProblemDetailsService problems)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var id = Guid.TryParse(context.User.FindFirst("sub")?.Value, out var g) ? g : Guid.Empty;
            var loaded = id == Guid.Empty ? null : await access.GetAsync(id, context.RequestAborted);
            if (loaded is null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await problems.WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context,
                    ProblemDetails = { Status = 401, Title = "Unauthorized", Detail = "This account is disabled or no longer exists." },
                });
                return;
            }
            context.Items[ItemKey] = loaded;
        }
        await next(context);
    }
}

// The caller's id comes from the JWT; permissions come from AccessMiddleware (database, not token).
public class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private UserAccess? Access => accessor.HttpContext?.Items[AccessMiddleware.ItemKey] as UserAccess;
    public Guid? UserId => Access?.UserId;
    public bool Has(string permission) => Access?.Permissions.Contains(permission) == true;
    public IReadOnlyCollection<int> AssignedWarehouseIds => Access?.WarehouseIds ?? [];
}

/// <summary>
/// One place that maps exceptions to HTTP status codes, as RFC 7807 ProblemDetails JSON.
/// Controllers stay free of try/catch. Unexpected errors return a generic 500 (no stack traces to clients).
/// </summary>
public class GlobalExceptionHandler(IProblemDetailsService problems, ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception ex, CancellationToken ct)
    {
        var (status, title) = ex switch
        {
            DomainException => (StatusCodes.Status400BadRequest, "Invalid request"),
            AuthenticationFailedException => (StatusCodes.Status401Unauthorized, "Unauthorized"),
            ForbiddenException => (StatusCodes.Status403Forbidden, "Forbidden"),
            NotFoundException => (StatusCodes.Status404NotFound, "Not found"),
            ConflictException => (StatusCodes.Status409Conflict, "Conflict"),
            BadHttpRequestException => (StatusCodes.Status400BadRequest, "Bad request"),
            _ => (StatusCodes.Status500InternalServerError, "Something went wrong"),
        };

        if (status == 500) logger.LogError(ex, "Unhandled exception on {Method} {Path}", http.Request.Method, http.Request.Path);
        else if (status == 409) logger.LogInformation("Conflict on {Path}: {Message}", http.Request.Path, ex.Message);

        http.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            Exception = ex,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title,
                Detail = status == 500 ? "An unexpected error occurred." : ex.Message,
                Extensions = { ["correlationId"] = http.TraceIdentifier },
            },
        });
    }
}

// Every request gets an id (from the X-Correlation-ID header, or a new one). It is echoed back
// and attached to every log line, so one request can be traced across logs.
public class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    private const string Header = "X-Correlation-ID";

    public async Task InvokeAsync(HttpContext context)
    {
        var id = context.Request.Headers[Header].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64) id = Guid.NewGuid().ToString("N");
        context.TraceIdentifier = id;
        context.Response.Headers[Header] = id;

        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            await next(context);
            logger.LogInformation("{Method} {Path} -> {StatusCode} in {ElapsedMs:0} ms", context.Request.Method,
                context.Request.Path, context.Response.StatusCode, System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }
}

// Adds the "Authorize" button to Swagger UI so you can paste a JWT and call protected endpoints.
internal sealed class BearerSecurityTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken ct)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Paste the accessToken from POST /api/auth/login",
        };
        document.Security ??= [];
        document.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", document)] = [] });
        return Task.CompletedTask;
    }
}
