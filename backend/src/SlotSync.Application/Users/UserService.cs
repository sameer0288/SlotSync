using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Auth;
using SlotSync.Application.Common;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Enums;
using SlotSync.Domain.Exceptions;

namespace SlotSync.Application.Users;

public record UserQuery(string? Search = null, UserRole? Role = null, int Page = 1, int PageSize = 20);
public record UpdateUserRequest(UserRole Role, bool IsActive);
public record AuditLogDto(long Id, Guid? UserId, string? UserName, string Action, string EntityType, string EntityId, string? Details, DateTime CreatedAtUtc);

// Admin-only operations (enforced by [Authorize(Roles = "Admin")] on the controller).
public class UserService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    public Task<PagedResult<UserDto>> ListAsync(UserQuery q, CancellationToken ct)
    {
        var query = db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q.Search))
            query = query.Where(u => u.FullName.Contains(q.Search) || u.Email.Contains(q.Search)); // parameterized LIKE, no SQL injection
        if (q.Role is not null)
            query = query.Where(u => u.Role == q.Role);
        return query.OrderBy(u => u.FullName).Select(AuthService.ToDto).ToPagedAsync(q.Page, q.PageSize, ct);
    }

    public async Task<UserDto> UpdateAsync(Guid id, UpdateUserRequest request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException(nameof(User), id);
        if (id == currentUser.UserId && (request.Role != UserRole.Admin || !request.IsActive))
            throw new DomainException("You cannot remove your own admin access.");

        user.Role = request.Role;
        user.IsActive = request.IsActive;
        db.Audit(currentUser.UserId, "user.updated", nameof(User), id, clock.UtcNow(), $"role={request.Role}, active={request.IsActive}");
        await db.SaveChangesAsync(ct);
        return AuthService.MapUser(user);
    }

    public Task<PagedResult<AuditLogDto>> AuditLogsAsync(int page, int pageSize, CancellationToken ct) =>
        db.AuditLogs.AsNoTracking()
            .OrderByDescending(a => a.Id)
            .Select(a => new AuditLogDto(a.Id, a.UserId,
                db.Users.Where(u => u.Id == a.UserId).Select(u => u.FullName).FirstOrDefault(),
                a.Action, a.EntityType, a.EntityId, a.Details, a.CreatedAtUtc))
            .ToPagedAsync(page, pageSize, ct);
}
