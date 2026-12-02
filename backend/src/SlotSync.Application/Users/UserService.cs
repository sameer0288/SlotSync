using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Access;
using SlotSync.Application.Auth;
using SlotSync.Application.Common;
using SlotSync.Domain.Access;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Inventory;

namespace SlotSync.Application.Users;

public record UserQuery(string? Search = null, string? Role = null, int Page = 1, int PageSize = 20);
public record SetUserStatusRequest(bool IsActive);
public record SetUserRolesRequest([Required, MinLength(1)] List<int> RoleIds);
public record SetUserWarehousesRequest([Required] List<int> WarehouseIds);
public record AuditLogDto(long Id, Guid? UserId, string? UserName, string Action, string EntityType, string EntityId, string? Details, DateTime CreatedAtUtc);

/// <summary>
/// User administration. Privilege-escalation guard (applies to every change):
///  - nobody changes their own roles or status;
///  - you may only manage a user whose permissions you fully hold yourself;
///  - you may only grant roles whose permissions you fully hold yourself (so only a Super Admin can make a Super Admin).
/// </summary>
public class UserService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    public Task<PagedResult<UserDto>> ListAsync(UserQuery q, CancellationToken ct)
    {
        var query = db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q.Search))
            query = query.Where(u => u.FullName.Contains(q.Search) || u.Email.Contains(q.Search)); // parameterized LIKE, no SQL injection
        if (!string.IsNullOrWhiteSpace(q.Role))
            query = query.Where(u => u.Roles.Any(r => r.Role.Name == q.Role));
        return query.OrderBy(u => u.FullName).Select(AuthService.ToDto).ToPagedAsync(q.Page, q.PageSize, ct);
    }

    public async Task<UserDto> SetStatusAsync(Guid id, SetUserStatusRequest request, CancellationToken ct)
    {
        var user = await LoadManageable(id, ct);
        user.IsActive = request.IsActive;
        db.Audit(currentUser.UserId, request.IsActive ? "user.enabled" : "user.disabled", nameof(User), id, clock.UtcNow());
        await db.SaveChangesAsync(ct);
        AccessService.InvalidateAll(); // a disabled user is locked out on their next request
        return await GetAsync(id, ct);
    }

    public async Task<UserDto> SetRolesAsync(Guid id, SetUserRolesRequest request, CancellationToken ct)
    {
        var user = await LoadManageable(id, ct);
        var roleIds = request.RoleIds.Distinct().ToList();
        var roles = await db.Roles.AsNoTracking().Where(r => roleIds.Contains(r.Id))
            .Select(r => new { r.Id, r.Name, Codes = r.Permissions.Select(p => p.Permission.Code).ToList() })
            .ToListAsync(ct);
        if (roles.Count != roleIds.Count) throw new DomainException("One or more roles do not exist.");

        var beyond = roles.Where(r => r.Codes.Any(c => !currentUser.Has(c))).Select(r => r.Name).ToList();
        if (beyond.Count > 0)
            throw new ForbiddenException($"You cannot grant roles with permissions you don't have: {string.Join(", ", beyond)}.");

        // Diff, not delete-all + re-add: re-adding a kept (UserId, RoleId) pair would clash with its tracked deletion.
        db.UserRoles.RemoveRange(user.Roles.Where(r => !roleIds.Contains(r.RoleId)));
        user.Roles.AddRange(roleIds.Where(r => user.Roles.All(x => x.RoleId != r))
            .Select(r => new UserRoleAssignment { UserId = id, RoleId = r }).ToList());
        db.Audit(currentUser.UserId, "user.roles_changed", nameof(User), id, clock.UtcNow(), string.Join(", ", roles.Select(r => r.Name)));
        await db.SaveChangesAsync(ct);
        AccessService.InvalidateAll();
        return await GetAsync(id, ct);
    }

    // Which warehouses a scoped user (no warehouse.all) may work in. You can only hand out warehouses you can access.
    public async Task<UserDto> SetWarehousesAsync(Guid id, SetUserWarehousesRequest request, CancellationToken ct)
    {
        var user = await LoadManageable(id, ct);
        var ids = request.WarehouseIds.Distinct().ToList();
        if (await db.Warehouses.CountAsync(w => ids.Contains(w.Id), ct) != ids.Count) throw new DomainException("One or more warehouses do not exist.");
        foreach (var w in ids) currentUser.EnsureWarehouse(w);

        var current = await db.UserWarehouses.Where(uw => uw.UserId == id).ToListAsync(ct);
        db.UserWarehouses.RemoveRange(current.Where(c => !ids.Contains(c.WarehouseId)));
        db.UserWarehouses.AddRange(ids.Where(w => current.All(c => c.WarehouseId != w)).Select(w => new UserWarehouse { UserId = id, WarehouseId = w }));
        db.Audit(currentUser.UserId, "user.warehouses_changed", nameof(User), id, clock.UtcNow(), string.Join(",", ids));
        await db.SaveChangesAsync(ct);
        AccessService.InvalidateAll();
        return await GetAsync(id, ct);
    }

    public Task<PagedResult<AuditLogDto>> AuditLogsAsync(int page, int pageSize, CancellationToken ct) =>
        db.AuditLogs.AsNoTracking()
            .OrderByDescending(a => a.Id)
            .Select(a => new AuditLogDto(a.Id, a.UserId,
                db.Users.Where(u => u.Id == a.UserId).Select(u => u.FullName).FirstOrDefault(),
                a.Action, a.EntityType, a.EntityId, a.Details, a.CreatedAtUtc))
            .ToPagedAsync(page, pageSize, ct);

    private async Task<User> LoadManageable(Guid id, CancellationToken ct)
    {
        if (id == currentUser.UserId) throw new ForbiddenException("You cannot change your own roles or status.");
        var user = await db.Users.Include(u => u.Roles).FirstOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw new NotFoundException(nameof(User), id);

        var targetCodes = await db.UserRoles.Where(ur => ur.UserId == id)
            .SelectMany(ur => ur.Role.Permissions.Select(p => p.Permission.Code)).Distinct().ToListAsync(ct);
        if (targetCodes.Any(c => !currentUser.Has(c)))
            throw new ForbiddenException("This user has permissions you don't have, so you cannot change their account.");
        return user;
    }

    private Task<UserDto> GetAsync(Guid id, CancellationToken ct) =>
        db.Users.AsNoTracking().Where(u => u.Id == id).Select(AuthService.ToDto).FirstAsync(ct);
}
