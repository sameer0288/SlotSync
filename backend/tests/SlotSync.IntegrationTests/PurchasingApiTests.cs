using System.Net;
using System.Net.Http.Json;
using SlotSync.Application.Common;
using SlotSync.Application.Inventory;
using SlotSync.Domain.Access;
using SlotSync.Domain.Inventory;

namespace SlotSync.IntegrationTests;

public class PurchasingApiTests(SlotSyncFactory factory) : IClassFixture<SlotSyncFactory>
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = SlotSyncFactory.Json;
    private static async Task<T> Read<T>(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<T>(Json))!;

    private async Task<(HttpClient Admin, int Warehouse, int Dock, int Product, int Supplier)> Setup()
    {
        var cityId = await factory.SeedCityAndCategoryAsync();
        var (admin, _) = await factory.ClientWithRoleAsync(SystemRoles.SuperAdmin);
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var w = await Read<WarehouseDto>(await admin.PostAsJsonAsync("/api/warehouses", new SaveWarehouseRequest($"I-{tag}", "Inbound DC", "1 Rd", cityId)));
        var dock = await Read<WarehouseLocationDto>(await admin.PostAsJsonAsync($"/api/warehouses/{w.Id}/locations", new SaveWarehouseLocationRequest("RCV-01", "DOCK", LocationType.Receiving, 100)));
        var cat = await Read<ProductCategoryDto>(await admin.PostAsJsonAsync("/api/product-categories", new SaveProductCategoryRequest($"C {tag}", null)));
        var p = await Read<ProductDto>(await admin.PostAsJsonAsync("/api/products", new SaveProductRequest($"IN-{tag}", null, "Inbound item", null, cat.Id, UnitOfMeasure.Piece, 10, 15, 18, 5, false, null)));
        var s = await admin.PostAsJsonAsync("/api/suppliers", new SaveSupplierRequest($"S-{tag}", "Test Supplier", null, null, null, "29ABCDE1234F1Z5", "1 Market Rd", "Bengaluru", 30));
        Assert.Equal(HttpStatusCode.Created, s.StatusCode);
        return (admin, w.Id, dock.Id, p.Id, (await Read<SupplierDto>(s)).Id);
    }

    [Fact] // Buyer creates and submits, a second person approves, the warehouse receives: the end-to-end inbound flow over HTTP.
    public async Task Purchase_to_receipt_flow()
    {
        var (admin, w, dock, product, supplier) = await Setup();
        var (buyer, _) = await factory.ClientWithRoleAsync(SystemRoles.PurchaseManager);
        var (staff, staffId) = await factory.ClientWithRoleAsync(SystemRoles.Staff);
        await admin.PutAsJsonAsync($"/api/users/{staffId}/warehouses", new { warehouseIds = new[] { w } });

        var created = await buyer.PostAsJsonAsync("/api/purchase-orders",
            new SavePurchaseOrderRequest(supplier, w, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(5), null, [new(product, 20, 10, 18)]));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var po = await Read<PurchaseOrderDto>(created);
        Assert.Equal(236m, po.Total);

        // Staff can't create orders, only receive them.
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/purchase-orders",
            new SavePurchaseOrderRequest(supplier, w, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(5), null, [new(product, 1, 1, 0)]))).StatusCode);

        po = await Read<PurchaseOrderDto>(await buyer.PostAsJsonAsync($"/api/purchase-orders/{po.Id}/submit", new ReasonRequest(null, po.Version)));
        po = await Read<PurchaseOrderDto>(await admin.PostAsJsonAsync($"/api/purchase-orders/{po.Id}/approve", new ReasonRequest(null, po.Version)));
        Assert.Equal(PurchaseOrderStatus.Approved, po.Status);

        var full = await staff.GetFromJsonAsync<PurchaseOrderDto>($"/api/purchase-orders/{po.Id}", Json);
        var grn = await staff.PostAsJsonAsync("/api/goods-receipts", new CreateGoodsReceiptRequest(po.Id, "DC-1", null, [new(full!.Lines![0].Id, dock, 20, 20, 0, null, null)]));
        Assert.Equal(HttpStatusCode.Created, grn.StatusCode);
        Assert.Equal(PurchaseOrderStatus.Received, (await admin.GetFromJsonAsync<PurchaseOrderDto>($"/api/purchase-orders/{po.Id}", Json))!.Status);
        Assert.Equal(20, (await admin.GetFromJsonAsync<PagedResult<BalanceDto>>($"/api/inventory?warehouseId={w}", Json))!.Items.Single().OnHand);
    }

    [Fact]
    public async Task Invalid_gstin_is_rejected_and_sales_cannot_see_suppliers()
    {
        var (admin, _, _, _, _) = await Setup();
        var bad = await admin.PostAsJsonAsync("/api/suppliers", new SaveSupplierRequest("S-BAD", "Bad", null, null, null, "12345", "x", null, 30));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var (sales, _) = await factory.ClientWithRoleAsync(SystemRoles.SalesManager);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.GetAsync("/api/suppliers")).StatusCode);
    }

    [Fact] // Expected date in the past and duplicate product lines are refused.
    public async Task Purchase_order_validation()
    {
        var (admin, w, _, product, supplier) = await Setup();
        var past = await admin.PostAsJsonAsync("/api/purchase-orders",
            new SavePurchaseOrderRequest(supplier, w, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1), null, [new(product, 1, 1, 0)]));
        Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);
        var dup = await admin.PostAsJsonAsync("/api/purchase-orders",
            new SavePurchaseOrderRequest(supplier, w, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2), null, [new(product, 1, 1, 0), new(product, 2, 1, 0)]));
        Assert.Equal(HttpStatusCode.BadRequest, dup.StatusCode);
    }
}
