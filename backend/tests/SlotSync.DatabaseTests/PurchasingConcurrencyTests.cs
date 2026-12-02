using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SlotSync.Application.Inventory;
using SlotSync.Domain.Access;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Inventory;

namespace SlotSync.DatabaseTests;

[Collection(SqlServerCollection.Name)]
public class PurchasingConcurrencyTests(SqlServerFixture sql)
{
    private static readonly string[] Perms = [Permissions.PurchaseView, Permissions.PurchaseCreate, Permissions.PurchaseApprove, Permissions.GoodsReceiptCreate, Permissions.WarehouseAll];

    [Fact] // Two clerks post a GRN for the same PO at the same moment, 60 + 60 against 100 ordered: one must lose.
    public async Task Parallel_receipts_cannot_over_receive_a_purchase_order()
    {
        var tag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Guid poId, userA, userB;
        int lineId, dock;
        await using (var db = sql.NewContext())
        {
            var w = new Warehouse { Code = $"P-{tag}", Name = "PO DC", Address = "x", City = new City { Name = $"C{tag}", Country = "India" } };
            w.Locations.Add(new WarehouseLocation { Code = "RCV", Zone = "DOCK", Type = LocationType.Receiving });
            var p = new Product { Sku = $"PO-{tag}", Name = "Item", Category = new ProductCategory { Name = $"Cat {tag}" } };
            var s = new Supplier { Code = $"S-{tag}", Name = "Supplier", Address = "x" };
            var a = new User { FullName = "A", Email = $"a{tag}@t.dev" };
            var b = new User { FullName = "B", Email = $"b{tag}@t.dev" };
            db.AddRange(w, p, s, a, b);
            await db.SaveChangesAsync();
            (userA, userB, dock) = (a.Id, b.Id, w.Locations[0].Id);

            var svc = Service(db, userA);
            var po = await svc.CreateAsync(new SavePurchaseOrderRequest(s.Id, w.Id, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3), null, [new(p.Id, 100, 10, 5)]), default);
            await svc.SubmitAsync(po.Id, new(null), default);
            await Service(db, userB).ApproveAsync(po.Id, new(null), default);
            (poId, lineId) = (po.Id, (await svc.GetAsync(po.Id, default)).Lines![0].Id);
        }

        var outcomes = await Task.WhenAll(new[] { userA, userB }.Select(async user =>
        {
            await using var db = sql.NewContext();
            try
            {
                await Service(db, user).ReceiveAsync(new CreateGoodsReceiptRequest(poId, null, null, [new(lineId, dock, 60, 60, 0, null, null)]), null, default);
                return "ok";
            }
            catch (Exception e) when (e is ConflictException or DomainException) { return "rejected"; }
        }));

        Assert.Equal(1, outcomes.Count(o => o == "ok"));
        await using var check = sql.NewContext();
        Assert.Equal(60, await check.PurchaseOrderLines.Where(l => l.Id == lineId).Select(l => l.QuantityReceived).FirstAsync());
        Assert.Equal(60, (await check.InventoryBalances.Where(b => b.LocationId == dock).Select(b => b.OnHand).ToListAsync()).Sum());
        Assert.Equal(1, await check.GoodsReceipts.CountAsync(g => g.PurchaseOrderId == poId));
    }

    private static PurchasingService Service(Infrastructure.Persistence.AppDbContext db, Guid user)
    {
        var me = new TestUser(user, Perms);
        return new PurchasingService(db, me, TimeProvider.System, new StockLedger(db, me, TimeProvider.System), Options.Create(new PurchasingOptions()));
    }
}
