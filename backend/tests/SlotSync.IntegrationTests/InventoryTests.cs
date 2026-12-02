using System.Net;
using System.Net.Http.Json;
using SlotSync.Application.Auth;
using SlotSync.Application.Common;
using SlotSync.Application.Inventory;
using SlotSync.Domain.Access;
using SlotSync.Domain.Inventory;

namespace SlotSync.IntegrationTests;

public class InventoryTests(SlotSyncFactory factory) : IClassFixture<SlotSyncFactory>
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = SlotSyncFactory.Json;

    private static async Task<T> Read<T>(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<T>(Json))!;

    private async Task<(HttpClient Admin, int CategoryId)> AdminWithCategory()
    {
        var cityId = await factory.SeedCityAndCategoryAsync();
        _ = cityId;
        var (admin, _) = await factory.ClientWithRoleAsync(SystemRoles.SuperAdmin);
        var cat = await admin.PostAsJsonAsync("/api/product-categories", new SaveProductCategoryRequest($"Cat {Guid.NewGuid():N}"[..20], null));
        Assert.Equal(HttpStatusCode.Created, cat.StatusCode);
        return (admin, (await Read<ProductCategoryDto>(cat)).Id);
    }

    private static SaveProductRequest NewProduct(int categoryId, string? sku = null, string? barcode = null) => new(
        sku ?? $"T-{Guid.NewGuid():N}"[..12].ToUpperInvariant(), barcode, "Test Product", null, categoryId, UnitOfMeasure.Piece,
        100m, 125.50m, 18m, 10m, false, null);

    private async Task<WarehouseDto> CreateWarehouse(HttpClient admin)
    {
        var cityId = await factory.SeedCityAndCategoryAsync();
        var res = await admin.PostAsJsonAsync("/api/warehouses",
            new SaveWarehouseRequest($"W-{Guid.NewGuid():N}"[..10].ToUpperInvariant(), "Test DC", "1 Dock Rd", cityId));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return await Read<WarehouseDto>(res);
    }

    // ---------------- Products ----------------

    [Fact]
    public async Task Product_crud_with_optimistic_concurrency()
    {
        var (admin, cat) = await AdminWithCategory();
        var res = await admin.PostAsJsonAsync("/api/products", NewProduct(cat));
        Assert.True(res.StatusCode == HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        var created = await Read<ProductDto>(res);
        Assert.Equal(125.50m, created.SellingPrice);

        // Two editors loaded the same version. The first save wins, the second gets 409 instead of silently overwriting.
        var first = await admin.PutAsJsonAsync($"/api/products/{created.Id}", NewProduct(cat, created.Sku) with { Name = "Edited A", Version = created.Version });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var second = await admin.PutAsJsonAsync($"/api/products/{created.Id}", NewProduct(cat, created.Sku) with { Name = "Edited B", Version = created.Version });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/products/{created.Id}")).StatusCode);
        var active = await admin.GetFromJsonAsync<PagedResult<ProductDto>>($"/api/products?search={created.Sku}", Json);
        Assert.Empty(active!.Items); // deactivated = hidden from the default (active) list, still in the database
    }

    [Fact]
    public async Task Duplicate_sku_or_barcode_returns_409()
    {
        var (admin, cat) = await AdminWithCategory();
        var sku = $"DUP-{Guid.NewGuid():N}"[..12].ToUpperInvariant();
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/products", NewProduct(cat, sku, "8901234567890"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/products", NewProduct(cat, sku))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/products", NewProduct(cat, barcode: "8901234567890"))).StatusCode);
    }

    [Theory]
    [InlineData("lowercase-sku", null)]   // SKU format
    [InlineData("OK-SKU-1", "8901234567892")] // EAN-13 with a wrong check digit (correct is 0)
    [InlineData("OK-SKU-2", "12AB")]       // barcode must be digits
    public async Task Invalid_product_input_returns_400(string sku, string? barcode)
    {
        var (admin, cat) = await AdminWithCategory();
        var res = await admin.PostAsJsonAsync("/api/products", NewProduct(cat, sku, barcode));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Staff_can_view_but_not_manage_products()
    {
        var (_, cat) = await AdminWithCategory();
        var (staff, _) = await factory.ClientWithRoleAsync(SystemRoles.Staff);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/api/products")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/products", NewProduct(cat))).StatusCode);
    }

    // ---------------- Warehouses + scope ----------------

    [Fact] // A Warehouse Manager only sees the warehouses assigned to them; others are 404.
    public async Task Warehouse_scope_limits_what_a_manager_sees()
    {
        var (admin, _) = await factory.ClientWithRoleAsync(SystemRoles.SuperAdmin);
        var mine = await CreateWarehouse(admin);
        var other = await CreateWarehouse(admin);
        var (manager, managerId) = await factory.ClientWithRoleAsync(SystemRoles.WarehouseManager);

        Assert.Empty((await manager.GetFromJsonAsync<List<WarehouseDto>>("/api/warehouses", Json))!); // nothing assigned yet

        var assign = await admin.PutAsJsonAsync($"/api/users/{managerId}/warehouses", new { warehouseIds = new[] { mine.Id } });
        Assert.Equal(mine.Id, Assert.Single((await Read<UserDto>(assign)).WarehouseIds));

        var visible = await manager.GetFromJsonAsync<List<WarehouseDto>>("/api/warehouses", Json);
        Assert.Equal(mine.Id, Assert.Single(visible!).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/warehouses/{other.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/warehouses/{other.Id}/locations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync("/api/warehouses",
            new SaveWarehouseRequest("NOPE-1", "x", "x", 1))).StatusCode); // view-only: no warehouse.manage
    }

    [Fact]
    public async Task Purchase_manager_sees_every_warehouse_without_assignment()
    {
        var (admin, _) = await factory.ClientWithRoleAsync(SystemRoles.SuperAdmin);
        var w = await CreateWarehouse(admin);
        var (purchase, _) = await factory.ClientWithRoleAsync(SystemRoles.PurchaseManager);
        Assert.Contains((await purchase.GetFromJsonAsync<List<WarehouseDto>>("/api/warehouses", Json))!, x => x.Id == w.Id);
    }

    [Fact]
    public async Task Generate_bins_is_idempotent_and_codes_are_unique_per_warehouse()
    {
        var (admin, _) = await factory.ClientWithRoleAsync(SystemRoles.SuperAdmin);
        var w = await CreateWarehouse(admin);

        var first = await admin.PostAsJsonAsync($"/api/warehouses/{w.Id}/locations/generate", new GenerateLocationsRequest("A", 4, 5, 40));
        Assert.Equal(20, (await Read<List<WarehouseLocationDto>>(first)).Count);
        var again = await admin.PostAsJsonAsync($"/api/warehouses/{w.Id}/locations/generate", new GenerateLocationsRequest("A", 4, 6, 40));
        Assert.Equal(4, (await Read<List<WarehouseLocationDto>>(again)).Count); // only level 06 is new

        var dup = await admin.PostAsJsonAsync($"/api/warehouses/{w.Id}/locations", new SaveWarehouseLocationRequest("A-01-01", "A", LocationType.Storage, 10));
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);

        var detail = await admin.GetFromJsonAsync<WarehouseDto>($"/api/warehouses/{w.Id}", Json);
        Assert.Equal(24, detail!.LocationCount);
        Assert.Equal(24 * 40, detail.CapacityUnits); // warehouse capacity = sum of active storage bins
    }

    [Fact] // You can't hand out a warehouse you can't access yourself (same idea as roles).
    public async Task Cannot_assign_a_warehouse_outside_your_scope()
    {
        var (admin, _) = await factory.ClientWithRoleAsync(SystemRoles.SuperAdmin);
        var w = await CreateWarehouse(admin);
        // A custom role with users.manage but no warehouse.all, and no warehouses assigned.
        var role = await admin.PostAsJsonAsync("/api/roles", new SlotSync.Application.Access.SaveRoleRequest(
            $"HR {Guid.NewGuid():N}"[..12], null, [Permissions.UsersManage, Permissions.WorkspaceBook]));
        var (hr, _) = await factory.ClientWithRoleAsync((await Read<SlotSync.Application.Access.RoleDto>(role)).Name);
        var (_, targetId) = await factory.ClientWithRoleAsync(SystemRoles.Member);

        var res = await hr.PutAsJsonAsync($"/api/users/{targetId}/warehouses", new { warehouseIds = new[] { w.Id } });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }
}
