using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SlotSync.Domain.Access;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Enums;
using SlotSync.Infrastructure.Persistence;

namespace SlotSync.UnitTests;

public sealed class RbacSeederTests : IDisposable
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly AppDbContext _db;

    public RbacSeederTests()
    {
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
    }

    [Fact] // Running twice must not duplicate anything (it runs on every startup).
    public async Task Sync_is_idempotent()
    {
        await RbacSeeder.SyncAsync(_db);
        await RbacSeeder.SyncAsync(_db);

        Assert.Equal(Permissions.All.Count, await _db.AppPermissions.CountAsync());
        Assert.Equal(SystemRoles.All.Count, await _db.Roles.CountAsync());
        var super = await _db.Roles.Include(r => r.Permissions).SingleAsync(r => r.Name == SystemRoles.SuperAdmin);
        Assert.Equal(Permissions.All.Count, super.Permissions.Count);
    }

    [Fact] // Pre-RBAC users keep the same access after the upgrade.
    public async Task Legacy_users_are_mapped_to_equivalent_roles()
    {
        _db.Users.AddRange(
            new User { FullName = "A", Email = "a@x.dev", Role = UserRole.Admin },
            new User { FullName = "H", Email = "h@x.dev", Role = UserRole.Host },
            new User { FullName = "M", Email = "m@x.dev", Role = UserRole.Member });
        await _db.SaveChangesAsync();

        await RbacSeeder.SyncAsync(_db);

        var map = await _db.Users.Select(u => new { u.Email, Roles = u.Roles.Select(r => r.Role.Name).ToList() }).ToListAsync();
        Assert.Equal([SystemRoles.SuperAdmin], map.Single(u => u.Email == "a@x.dev").Roles);
        Assert.Equal([SystemRoles.WorkspaceHost], map.Single(u => u.Email == "h@x.dev").Roles);
        Assert.Equal([SystemRoles.Member], map.Single(u => u.Email == "m@x.dev").Roles);
    }

    [Fact] // A permission removed from a built-in role in code is removed from the database on the next sync.
    public async Task Built_in_role_permissions_are_reset_to_code()
    {
        await RbacSeeder.SyncAsync(_db);
        var member = await _db.Roles.Include(r => r.Permissions).SingleAsync(r => r.Name == SystemRoles.Member);
        member.Permissions.Add(new RolePermission { PermissionId = (await _db.AppPermissions.SingleAsync(p => p.Code == Permissions.UsersManage)).Id });
        await _db.SaveChangesAsync();

        await RbacSeeder.SyncAsync(_db);

        var codes = await _db.Roles.Where(r => r.Name == SystemRoles.Member).SelectMany(r => r.Permissions).Select(p => p.Permission.Code).ToListAsync();
        Assert.Equal([Permissions.WorkspaceBook], codes);
    }

    [Fact] // Every permission referenced by a built-in role must exist in the catalog (catches typos at test time).
    public void System_roles_reference_only_known_permissions()
    {
        var known = Permissions.All.Select(p => p.Code).ToHashSet();
        foreach (var (name, _, codes) in SystemRoles.All)
            Assert.All(codes, c => Assert.True(known.Contains(c), $"{name}: {c}"));
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }
}
