using Microsoft.EntityFrameworkCore;
using SlotSync.Domain.Access;
using SlotSync.Domain.Enums;

namespace SlotSync.Infrastructure.Persistence;

/// <summary>
/// Idempotent startup sync (all environments): makes the database match the permission catalog and the
/// built-in roles defined in code, and moves pre-RBAC users (legacy User.Role column) into UserRoles.
/// Custom roles created by admins are never touched.
/// </summary>
public static class RbacSeeder
{
    public static async Task SyncAsync(AppDbContext db, CancellationToken ct = default)
    {
        // 1. Permission catalog: add new codes, refresh descriptions. Codes removed from code stay (harmless) until cleaned up by a migration.
        var existing = await db.AppPermissions.ToDictionaryAsync(p => p.Code, ct);
        foreach (var (code, module, description) in Permissions.All)
        {
            if (existing.TryGetValue(code, out var p)) { p.Module = module; p.Description = description; }
            else db.AppPermissions.Add(existing[code] = new Permission { Code = code, Module = module, Description = description });
        }
        await db.SaveChangesAsync(ct);

        // 2. Built-in roles: create if missing and reset their permission list to the code definition.
        var roles = await db.Roles.Include(r => r.Permissions).Where(r => r.IsSystem).ToDictionaryAsync(r => r.Name, ct);
        foreach (var (name, description, codes) in SystemRoles.All)
        {
            if (!roles.TryGetValue(name, out var role))
            {
                role = new Role { Name = name, IsSystem = true };
                db.Roles.Add(role);
                roles[name] = role;
            }
            role.Description = description;
            var wanted = codes.Select(c => existing[c].Id).ToHashSet();
            role.Permissions.RemoveAll(rp => !wanted.Contains(rp.PermissionId));
            role.Permissions.AddRange(wanted.Where(id => role.Permissions.All(rp => rp.PermissionId != id))
                .Select(id => new RolePermission { PermissionId = id }));
        }
        await db.SaveChangesAsync(ct);

        // 3. Legacy users with no role yet: Admin -> Super Admin, Host -> Workspace Host, Member -> Member.
        var unmapped = await db.Users.Where(u => !u.Roles.Any()).Select(u => new { u.Id, u.Role }).ToListAsync(ct);
        foreach (var u in unmapped)
        {
            var name = u.Role switch { UserRole.Admin => SystemRoles.SuperAdmin, UserRole.Host => SystemRoles.WorkspaceHost, _ => SystemRoles.Member };
            db.UserRoles.Add(new UserRoleAssignment { UserId = u.Id, RoleId = roles[name].Id });
        }
        await db.SaveChangesAsync(ct);
    }
}
