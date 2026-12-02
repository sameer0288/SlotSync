using SlotSync.Domain.Access;
using Microsoft.EntityFrameworkCore;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Enums;
using SlotSync.Domain.Exceptions;

namespace SlotSync.Application.Common;

public record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => (int)Math.Ceiling(TotalCount / (double)PageSize);
}

public static class QueryExtensions
{
    // Runs two SQL queries: SELECT COUNT(*) and SELECT ... OFFSET/FETCH. Never loads the whole table.
    public static async Task<PagedResult<T>> ToPagedAsync<T>(this IQueryable<T> query, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var total = await query.CountAsync(ct);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<T>(items, page, pageSize, total);
    }
}

public static class Clock
{
    // JSON may arrive with an offset (Local kind) or none (Unspecified). Everything is stored as UTC.
    public static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    public static DateTime UtcNow(this TimeProvider clock) => clock.GetUtcNow().UtcDateTime;

    public static TimeZoneInfo Zone(string timeZoneId) => TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
}

public static class CurrentUserExtensions
{
    public static Guid RequireId(this ICurrentUser user) =>
        user.UserId ?? throw new AuthenticationFailedException("Authentication required.");

    // null = every warehouse (warehouse.all); otherwise only the assigned ones (possibly none).
    public static IReadOnlyCollection<int>? AllowedWarehouses(this ICurrentUser user) =>
        user.Has(Permissions.WarehouseAll) ? null : user.AssignedWarehouseIds;

    // Out-of-scope warehouses are reported as 404, not 403: don't reveal that they exist.
    public static void EnsureWarehouse(this ICurrentUser user, int warehouseId)
    {
        if (user.AllowedWarehouses() is { } ids && !ids.Contains(warehouseId)) throw new NotFoundException("Warehouse", warehouseId);
    }

    // workspace.admin = sees and manages every building/space/booking on the workspace marketplace.
    public static bool ManagesAllSpaces(this ICurrentUser user) => user.Has(Permissions.WorkspaceAdmin);

    // Workspace admins manage everything; hosts manage only the buildings they own.
    public static void EnsureCanManage(this ICurrentUser user, Location location)
    {
        if (user.ManagesAllSpaces()) return;
        if (user.Has(Permissions.WorkspaceHost) && location.HostId == user.UserId) return;
        throw new ForbiddenException("You can only manage your own locations.");
    }
}

public static class AuditExtensions
{
    public static void Audit(this IAppDbContext db, Guid? userId, string action, string entityType, object entityId, DateTime nowUtc, string? details = null) =>
        db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId.ToString()!,
            Details = details,
            CreatedAtUtc = nowUtc,
        });
}
