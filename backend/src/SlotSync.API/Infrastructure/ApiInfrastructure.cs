using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using SlotSync.Application.Common;
using SlotSync.Domain.Enums;
using SlotSync.Domain.Exceptions;

namespace SlotSync.API.Infrastructure;

public static class Policies
{
    public const string HostOrAdmin = "HostOrAdmin";
    public const string Admin = "Admin";
}

// Reads the caller's identity from the validated JWT claims.
public class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public Guid? UserId => Guid.TryParse(accessor.HttpContext?.User.FindFirst("sub")?.Value, out var id) ? id : null;
    public UserRole? Role => Enum.TryParse<UserRole>(accessor.HttpContext?.User.FindFirst("role")?.Value, out var r) ? r : null;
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
