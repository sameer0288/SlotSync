using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Access;
using SlotSync.Domain.Exceptions;

namespace SlotSync.Application.Access;

public record PermissionDto(string Code, string Module, string Description);
public record RoleDto(int Id, string Name, string? Description, bool IsSystem, int UserCount, List<string> Permissions);
public record SaveRoleRequest(
    [Required, StringLength(60, MinimumLength = 2)] string Name,
    [StringLength(300)] string? Description,
    [Required] List<string> Permissions);

/// <summary>System roles are defined in code and read-only; admins can add custom roles from the permission catalog.</summary>
public class RoleService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    public Task<List<PermissionDto>> PermissionsAsync(CancellationToken ct) =>
        db.AppPermissions.AsNoTracking().OrderBy(p => p.Module).ThenBy(p => p.Code)
            .Select(p => new PermissionDto(p.Code, p.Module, p.Description)).ToListAsync(ct);

    public Task<List<RoleDto>> ListAsync(CancellationToken ct) =>
        db.Roles.AsNoTracking().OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name)
            .Select(r => new RoleDto(r.Id, r.Name, r.Description, r.IsSystem,
                db.UserRoles.Count(ur => ur.RoleId == r.Id),
                r.Permissions.Select(p => p.Permission.Code).OrderBy(c => c).ToList()))
            .ToListAsync(ct);

    public async Task<RoleDto> CreateAsync(SaveRoleRequest request, CancellationToken ct)
    {
        var name = request.Name.Trim();
        if (await db.Roles.AnyAsync(r => r.Name == name, ct)) throw new ConflictException("A role with this name already exists.");
        var role = new Role { Name = name, Description = request.Description?.Trim() };
        role.Permissions = await ResolveGrantable(request.Permissions, ct);
        db.Roles.Add(role);
        await db.SaveChangesAsync(ct);
        db.Audit(currentUser.UserId, "role.created", nameof(Role), role.Id, clock.UtcNow(), string.Join(", ", request.Permissions));
        await db.SaveChangesAsync(ct);
        return await GetAsync(role.Id, ct);
    }

    public async Task<RoleDto> UpdateAsync(int id, SaveRoleRequest request, CancellationToken ct)
    {
        var role = await LoadCustom(id, ct);
        var name = request.Name.Trim();
        if (await db.Roles.AnyAsync(r => r.Name == name && r.Id != id, ct)) throw new ConflictException("A role with this name already exists.");
        // Editing a role changes every holder's access, so you must hold everything it currently grants too.
        if (role.Permissions.Any(p => !currentUser.Has(p.Permission.Code)))
            throw new ForbiddenException("This role grants permissions you don't have.");

        role.Name = name;
        role.Description = request.Description?.Trim();
        role.Permissions.Clear();
        role.Permissions.AddRange(await ResolveGrantable(request.Permissions, ct));
        db.Audit(currentUser.UserId, "role.updated", nameof(Role), id, clock.UtcNow(), string.Join(", ", request.Permissions));
        await db.SaveChangesAsync(ct);
        AccessService.InvalidateAll();
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        var role = await LoadCustom(id, ct);
        if (await db.UserRoles.AnyAsync(ur => ur.RoleId == id, ct))
            throw new ConflictException("Remove this role from all users before deleting it.");
        db.Roles.Remove(role);
        db.Audit(currentUser.UserId, "role.deleted", nameof(Role), id, clock.UtcNow(), role.Name);
        await db.SaveChangesAsync(ct);
    }

    private async Task<Role> LoadCustom(int id, CancellationToken ct)
    {
        var role = await db.Roles.Include(r => r.Permissions).ThenInclude(p => p.Permission).FirstOrDefaultAsync(r => r.Id == id, ct)
                   ?? throw new NotFoundException(nameof(Role), id);
        if (role.IsSystem) throw new DomainException("Built-in roles are defined by the system and cannot be changed.");
        return role;
    }

    // Unknown codes are a client error; codes the caller doesn't hold are an escalation attempt.
    private async Task<List<RolePermission>> ResolveGrantable(List<string> codes, CancellationToken ct)
    {
        var wanted = codes.Distinct().ToList();
        if (wanted.Count == 0) throw new DomainException("A role needs at least one permission.");
        var found = await db.AppPermissions.Where(p => wanted.Contains(p.Code)).ToListAsync(ct);
        var unknown = wanted.Except(found.Select(p => p.Code)).ToList();
        if (unknown.Count > 0) throw new DomainException($"Unknown permissions: {string.Join(", ", unknown)}.");
        var notHeld = wanted.Where(c => !currentUser.Has(c)).ToList();
        if (notHeld.Count > 0) throw new ForbiddenException($"You cannot grant permissions you don't have: {string.Join(", ", notHeld)}.");
        return found.Select(p => new RolePermission { PermissionId = p.Id }).ToList();
    }

    private async Task<RoleDto> GetAsync(int id, CancellationToken ct) =>
        (await ListAsync(ct)).First(r => r.Id == id);
}
