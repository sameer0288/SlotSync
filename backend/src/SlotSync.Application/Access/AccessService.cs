using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SlotSync.Application.Common;

namespace SlotSync.Application.Access;

public record UserAccess(Guid UserId, IReadOnlyList<string> Roles, IReadOnlySet<string> Permissions, IReadOnlyList<int> WarehouseIds);

/// <summary>
/// Loads a user's roles and effective permissions (union over all their roles), cached for 60 s.
/// Returns null for unknown or deactivated users, so the API rejects their still-valid JWT.
/// </summary>
public class AccessService(IAppDbContext db, IMemoryCache cache)
{
    // Bumped on any role/permission/user-status change: every cached entry becomes unreachable at once.
    // shortcut: in-process cache; with several API instances use a shared cache or a pub/sub invalidation.
    private static int _generation;

    public static void InvalidateAll() => Interlocked.Increment(ref _generation);

    public Task<UserAccess?> GetAsync(Guid userId, CancellationToken ct) =>
        cache.GetOrCreateAsync($"access:{Volatile.Read(ref _generation)}:{userId}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60);
            if (!await db.Users.AnyAsync(u => u.Id == userId && u.IsActive, ct)) return null;
            return new UserAccess(userId, await RoleNamesAsync(db, userId, ct), (await PermissionCodesAsync(db, userId, ct)).ToHashSet(),
                await db.UserWarehouses.Where(uw => uw.UserId == userId).Select(uw => uw.WarehouseId).ToListAsync(ct));
        });

    // Flat joins (UserRoles -> Roles -> RolePermissions -> Permissions) rather than nested projections:
    // portable to every provider (SQLite has no APPLY) and one simple index seek each on SQL Server.
    public static Task<List<string>> RoleNamesAsync(IAppDbContext db, Guid userId, CancellationToken ct) =>
        db.UserRoles.Where(ur => ur.UserId == userId).Select(ur => ur.Role.Name).OrderBy(n => n).ToListAsync(ct);

    public static Task<List<string>> PermissionCodesAsync(IAppDbContext db, Guid userId, CancellationToken ct) =>
        db.UserRoles.Where(ur => ur.UserId == userId)
            .SelectMany(ur => ur.Role.Permissions).Select(rp => rp.Permission.Code)
            .Distinct().OrderBy(c => c).ToListAsync(ct);
}
