using System.Net;
using System.Net.Http.Json;
using SlotSync.Application.Common;
using SlotSync.Application.Inventory;
using SlotSync.Domain.Access;
using SlotSync.Domain.Inventory;

namespace SlotSync.IntegrationTests;

public class StockApiTests(SlotSyncFactory factory) : IClassFixture<SlotSyncFactory>
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = SlotSyncFactory.Json;
    private static async Task<T> Read<T>(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<T>(Json))!;

    private async Task<(HttpClient Admin, int WarehouseId, int BinId, int ProductId)> Setup()
    {
        var cityId = await factory.SeedCityAndCategoryAsync();
        var (admin, _) = await factory.ClientWithRoleAsync(SystemRoles.SuperAdmin);
        var tag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var w = await Read<WarehouseDto>(await admin.PostAsJsonAsync("/api/warehouses", new SaveWarehouseRequest($"S-{tag}", "Stock DC", "1 Rd", cityId)));
        var bin = await Read<WarehouseLocationDto>(await admin.PostAsJsonAsync($"/api/warehouses/{w.Id}/locations", new SaveWarehouseLocationRequest("A-01", "A", LocationType.Storage, 50)));
        var cat = await Read<ProductCategoryDto>(await admin.PostAsJsonAsync("/api/product-categories", new SaveProductCategoryRequest($"C {tag}", null)));
        var p = await Read<ProductDto>(await admin.PostAsJsonAsync("/api/products",
            new SaveProductRequest($"STK-{tag}", null, "Stock item", null, cat.Id, UnitOfMeasure.Piece, 10, 15, 18, 5, false, null)));
        return (admin, w.Id, bin.Id, p.Id);
    }

    [Fact]
    public async Task Stock_in_then_over_issue_returns_409_and_idempotent_retry_posts_once()
    {
        var (admin, w, bin, product) = await Setup();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/inventory/stock-in") { Content = JsonContent.Create(new StockInRequest(product, bin, 10, null, null, null, "PO-1")) };
        req.Headers.Add("Idempotency-Key", "same-key-1");
        var first = await Read<MovementDto>(await admin.SendAsync(req));
        var retry = new HttpRequestMessage(HttpMethod.Post, "/api/inventory/stock-in") { Content = JsonContent.Create(new StockInRequest(product, bin, 10, null, null, null, "PO-1")) };
        retry.Headers.Add("Idempotency-Key", "same-key-1");
        Assert.Equal(first.Id, (await Read<MovementDto>(await admin.SendAsync(retry))).Id);

        var stock = await admin.GetFromJsonAsync<PagedResult<BalanceDto>>($"/api/inventory?warehouseId={w}", Json);
        var balance = Assert.Single(stock!.Items);
        Assert.Equal(10, balance.OnHand); // not 20

        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/inventory/stock-out", new StockOutRequest(balance.Id, 11, null))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/inventory/stock-out", new StockOutRequest(balance.Id, 4, null))).StatusCode);
        var history = await admin.GetFromJsonAsync<PagedResult<MovementDto>>($"/api/inventory/movements?productId={product}", Json);
        Assert.Equal([MovementType.Issue, MovementType.Receipt], history!.Items.Select(m => m.Type));
    }

    [Fact] // View-only roles can read stock but not change it.
    public async Task Sales_manager_can_view_stock_but_not_move_it()
    {
        var (_, _, bin, product) = await Setup();
        var (sales, _) = await factory.ClientWithRoleAsync(SystemRoles.SalesManager);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/inventory")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync("/api/inventory/stock-in", new StockInRequest(product, bin, 1, null, null, null, null))).StatusCode);
    }

    [Fact] // Request by one user, approval by another, over HTTP.
    public async Task Adjustment_flow_over_http()
    {
        var (admin, w, bin, product) = await Setup();
        await admin.PostAsJsonAsync("/api/inventory/stock-in", new StockInRequest(product, bin, 10, null, null, null, null));
        var balance = (await admin.GetFromJsonAsync<PagedResult<BalanceDto>>($"/api/inventory?warehouseId={w}", Json))!.Items.Single();

        var (inventory, inventoryId) = await factory.ClientWithRoleAsync(SystemRoles.InventoryManager);
        await admin.PutAsJsonAsync($"/api/users/{inventoryId}/warehouses", new { warehouseIds = new[] { w } });
        var created = await inventory.PostAsJsonAsync("/api/inventory/adjustments", new CreateAdjustmentRequest(w, AdjustmentReason.Lost, "missing", [new(balance.Id, -2)]));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var adj = await Read<AdjustmentDto>(created);

        // Inventory Manager may request but not approve (no inventory.approve).
        Assert.Equal(HttpStatusCode.Forbidden, (await inventory.PostAsJsonAsync($"/api/inventory/adjustments/{adj.Id}/approve", new DecisionRequest(null))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/inventory/adjustments/{adj.Id}/approve", new DecisionRequest("ok"))).StatusCode);
        Assert.Equal(8, (await admin.GetFromJsonAsync<PagedResult<BalanceDto>>($"/api/inventory?warehouseId={w}", Json))!.Items.Single().OnHand);
    }

    [Fact] // A scoped manager can send stock to a DC outside their scope (destinations list), but can't see its stock.
    public async Task Transfer_destinations_include_warehouses_outside_scope()
    {
        var (admin, w, _, _) = await Setup();
        var (other, _, _, _) = await Setup();
        _ = other;
        var (manager, managerId) = await factory.ClientWithRoleAsync(SystemRoles.WarehouseManager);
        await admin.PutAsJsonAsync($"/api/users/{managerId}/warehouses", new { warehouseIds = new[] { w } });

        var destinations = await manager.GetFromJsonAsync<List<WarehouseRef>>("/api/warehouses/destinations", Json);
        Assert.True(destinations!.Count >= 2);
        Assert.Single((await manager.GetFromJsonAsync<List<WarehouseDto>>("/api/warehouses", Json))!);
    }
}
