using System.Net;
using System.Net.Http.Json;
using SlotSync.Application.Access;
using SlotSync.Application.Auth;
using SlotSync.Domain.Access;

namespace SlotSync.IntegrationTests;

public class RbacTests(SlotSyncFactory factory) : IClassFixture<SlotSyncFactory>
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = SlotSyncFactory.Json;

    private async Task<int> RoleId(HttpClient admin, string name) =>
        (await admin.GetFromJsonAsync<List<RoleDto>>("/api/roles", Json))!.Single(r => r.Name == name).Id;

    [Fact] // /auth/me tells the frontend exactly what this user may do.
    public async Task Me_returns_effective_permissions_of_all_roles()
    {
        var (client, _) = await factory.ClientWithRoleAsync(SystemRoles.FinanceManager, SystemRoles.WorkspaceHost);
        var me = (await client.GetFromJsonAsync<MeDto>("/api/auth/me", Json))!;

        Assert.Equal([SystemRoles.FinanceManager, SystemRoles.WorkspaceHost], me.Roles);
        Assert.Contains(Permissions.InvoiceManage, me.Permissions);
        Assert.Contains(Permissions.WorkspaceHost, me.Permissions);
        Assert.DoesNotContain(Permissions.UsersManage, me.Permissions);
    }

    [Fact] // Backend enforcement, not just hidden menus.
    public async Task Missing_permission_returns_403()
    {
        var (finance, _) = await factory.ClientWithRoleAsync(SystemRoles.FinanceManager);
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.GetAsync("/api/audit-logs")).StatusCode);

        var (warehouse, _) = await factory.ClientWithRoleAsync(SystemRoles.WarehouseManager);
        Assert.Equal(HttpStatusCode.Forbidden, (await warehouse.GetAsync("/api/resources/mine")).StatusCode);
    }

    [Fact] // Permissions are loaded per request, so disabling a user locks out their still-valid JWT immediately.
    public async Task Disabled_user_is_rejected_on_next_request()
    {
        var (admin, _) = await factory.ClientWithRoleAsync(SystemRoles.SuperAdmin);
        var (staff, staffId) = await factory.ClientWithRoleAsync(SystemRoles.Staff);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/api/auth/me")).StatusCode);

        var off = await admin.PutAsJsonAsync($"/api/users/{staffId}/status", new { isActive = false });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await staff.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact] // Privilege escalation guard: you can't grant what you don't hold.
    public async Task Org_admin_cannot_create_a_super_admin_but_can_assign_lower_roles()
    {
        var (orgAdmin, _) = await factory.ClientWithRoleAsync(SystemRoles.OrgAdmin);
        var (_, targetId) = await factory.ClientWithRoleAsync(SystemRoles.Member);

        var super = await orgAdmin.PutAsJsonAsync($"/api/users/{targetId}/roles", new { roleIds = new[] { await RoleId(orgAdmin, SystemRoles.SuperAdmin) } });
        Assert.Equal(HttpStatusCode.Forbidden, super.StatusCode);

        var ok = await orgAdmin.PutAsJsonAsync($"/api/users/{targetId}/roles", new { roleIds = new[] { await RoleId(orgAdmin, SystemRoles.WarehouseManager) } });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal([SystemRoles.WarehouseManager], (await ok.Content.ReadFromJsonAsync<UserDto>(Json))!.Roles);
    }

    [Fact]
    public async Task Org_admin_cannot_touch_a_super_admin_account()
    {
        var (orgAdmin, _) = await factory.ClientWithRoleAsync(SystemRoles.OrgAdmin);
        var (_, superId) = await factory.ClientWithRoleAsync(SystemRoles.SuperAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, (await orgAdmin.PutAsJsonAsync($"/api/users/{superId}/status", new { isActive = false })).StatusCode);
    }

    [Fact]
    public async Task Nobody_can_change_their_own_roles()
    {
        var (admin, adminId) = await factory.ClientWithRoleAsync(SystemRoles.SuperAdmin);
        var res = await admin.PutAsJsonAsync($"/api/users/{adminId}/roles", new { roleIds = new[] { await RoleId(admin, SystemRoles.Member) } });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Custom_roles_only_contain_permissions_the_creator_holds()
    {
        var (orgAdmin, _) = await factory.ClientWithRoleAsync(SystemRoles.OrgAdmin);
        var name = $"Night shift {Guid.NewGuid():N}"[..20];

        var created = await orgAdmin.PostAsJsonAsync("/api/roles",
            new SaveRoleRequest(name, "Picks and packs", [Permissions.InventoryView, Permissions.InventoryMove]));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        // config.manage belongs to Super Admin only.
        var escalate = await orgAdmin.PostAsJsonAsync("/api/roles", new SaveRoleRequest(name + "x", null, [Permissions.ConfigManage]));
        Assert.Equal(HttpStatusCode.Forbidden, escalate.StatusCode);

        var unknown = await orgAdmin.PostAsJsonAsync("/api/roles", new SaveRoleRequest(name + "y", null, ["made.up"]));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Built_in_roles_are_read_only()
    {
        var (admin, _) = await factory.ClientWithRoleAsync(SystemRoles.SuperAdmin);
        var id = await RoleId(admin, SystemRoles.Staff);
        var res = await admin.PutAsJsonAsync($"/api/roles/{id}", new SaveRoleRequest("Staff", null, [Permissions.InventoryView]));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact] // Self-registration can never yield a staff role, even if a client sends extra fields.
    public async Task Self_registration_gets_member_or_host_only()
    {
        var (member, _) = await factory.RegisterAsync(isHost: false);
        var (host, _) = await factory.RegisterAsync(isHost: true);
        Assert.Equal([SystemRoles.Member], (await member.GetFromJsonAsync<MeDto>("/api/auth/me", Json))!.Roles);
        Assert.Equal([SystemRoles.WorkspaceHost], (await host.GetFromJsonAsync<MeDto>("/api/auth/me", Json))!.Roles);
    }
}
