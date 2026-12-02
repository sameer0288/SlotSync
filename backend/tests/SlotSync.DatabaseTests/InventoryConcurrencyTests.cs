using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Application.Inventory;
using SlotSync.Domain.Access;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Inventory;

namespace SlotSync.DatabaseTests;

[Collection(SqlServerCollection.Name)]
public class InventoryConcurrencyTests(SqlServerFixture sql)
{
    private static readonly string[] Perms =
    [
        Permissions.InventoryView, Permissions.InventoryMove, Permissions.InventoryAdjust, Permissions.InventoryApprove,
        Permissions.InventoryTransfer, Permissions.WarehouseAll,
    ];

    private record Setup(int WarehouseId, int BinA, int BinB, int ProductId, Guid UserA, Guid UserB);

    private async Task<Setup> Seed()
    {
        await using var db = sql.NewContext();
        var tag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var w = new Warehouse { Code = $"T-{tag}", Name = "Race DC", Address = "x", City = new City { Name = $"C{tag}", Country = "India" } };
        w.Locations.AddRange([new WarehouseLocation { Code = "A-1", Zone = "A" }, new WarehouseLocation { Code = "A-2", Zone = "A" }]);
        var p = new Product { Sku = $"RACE-{tag}", Name = "Race item", Category = new ProductCategory { Name = $"Cat {tag}" } };
        var a = new User { FullName = "A", Email = $"a{tag}@t.dev" };
        var b = new User { FullName = "B", Email = $"b{tag}@t.dev" };
        db.AddRange(w, p, a, b);
        await db.SaveChangesAsync();
        return new Setup(w.Id, w.Locations[0].Id, w.Locations[1].Id, p.Id, a.Id, b.Id);
    }

    private (AppDbContextScope, InventoryService, StockDocumentService) Services(Guid user)
    {
        var db = sql.NewContext();
        var me = new TestUser(user, Perms);
        var ledger = new StockLedger(db, me, TimeProvider.System);
        return (new AppDbContextScope(db), new InventoryService(db, me, ledger), new StockDocumentService(db, me, TimeProvider.System, ledger));
    }

    private sealed class AppDbContextScope(Infrastructure.Persistence.AppDbContext db) : IAsyncDisposable
    {
        public Infrastructure.Persistence.AppDbContext Db => db;
        public ValueTask DisposeAsync() => db.DisposeAsync();
    }

    [Fact] // 50 pickers race for 30 units, 1 each: exactly 30 win, 20 get 409, stock ends at 0, never below.
    public async Task Fifty_parallel_stock_outs_never_oversell()
    {
        var s = await Seed();
        long balanceId;
        var (scope0, inv0, _) = Services(s.UserA);
        await using (scope0)
        {
            var receipt = await inv0.StockInAsync(new StockInRequest(s.ProductId, s.BinA, 30, null, null, null, null), null, default);
            balanceId = await scope0.Db.InventoryTransactions.Where(t => t.Id == receipt.Id).Select(t => t.BalanceId).FirstAsync();
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(async _ =>
        {
            var (scope, inv, _) = Services(s.UserA);
            await using (scope)
            {
                try { await inv.StockOutAsync(new StockOutRequest(balanceId, 1, "race"), null, default); return true; }
                catch (ConflictException) { return false; }
            }
        }));

        Assert.Equal(30, results.Count(ok => ok));
        Assert.Equal(20, results.Count(ok => !ok));
        await using var check = sql.NewContext();
        Assert.Equal(0, (await check.InventoryBalances.FirstAsync(b => b.Id == balanceId)).OnHand);
        Assert.Equal(0, (await check.InventoryTransactions.Where(t => t.BalanceId == balanceId).Select(t => t.OnHandDelta).ToListAsync()).Sum());
    }

    [Fact] // Moves A->B and B->A at the same time lock rows in the same order (location, product, batch): no deadlock victims.
    public async Task Opposite_direction_moves_do_not_deadlock()
    {
        var s = await Seed();
        long a, b;
        var (scope0, inv0, _) = Services(s.UserA);
        await using (scope0)
        {
            await inv0.StockInAsync(new StockInRequest(s.ProductId, s.BinA, 100, null, null, null, null), null, default);
            await inv0.StockInAsync(new StockInRequest(s.ProductId, s.BinB, 100, null, null, null, null), null, default);
            a = (await scope0.Db.InventoryBalances.FirstAsync(x => x.LocationId == s.BinA)).Id;
            b = (await scope0.Db.InventoryBalances.FirstAsync(x => x.LocationId == s.BinB)).Id;
        }

        await Task.WhenAll(Enumerable.Range(0, 40).Select(async i =>
        {
            var (scope, inv, _) = Services(s.UserA);
            await using (scope)
                await inv.MoveAsync(i % 2 == 0 ? new MoveStockRequest(a, s.BinB, 1, null) : new MoveStockRequest(b, s.BinA, 1, null), null, default);
        }));

        await using var check = sql.NewContext();
        var total = await check.InventoryBalances.Where(x => x.ProductId == s.ProductId).Select(x => x.OnHand).ToListAsync();
        Assert.Equal(200, total.Sum()); // nothing created or lost
    }

    [Fact] // Two approvers click Approve at the same moment: the claim lets exactly one post stock.
    public async Task Simultaneous_approvals_post_stock_once()
    {
        var s = await Seed();
        long balanceId;
        Guid adjId;
        var (scope0, inv0, docs0) = Services(s.UserA);
        await using (scope0)
        {
            var tx = await inv0.StockInAsync(new StockInRequest(s.ProductId, s.BinA, 50, null, null, null, null), null, default);
            balanceId = (await scope0.Db.InventoryTransactions.FirstAsync(t => t.Id == tx.Id)).BalanceId;
            adjId = (await docs0.CreateAdjustmentAsync(new CreateAdjustmentRequest(s.WarehouseId, AdjustmentReason.Lost, null, [new(balanceId, -10)]), default)).Id;
        }

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            var (scope, _, docs) = Services(s.UserB);
            await using (scope)
            {
                try { await docs.ApproveAdjustmentAsync(adjId, new(null), default); return "ok"; }
                catch (Exception e) when (e is ConflictException or DomainException) { return "rejected"; }
            }
        }));

        Assert.Equal(1, outcomes.Count(o => o == "ok"));
        await using var check = sql.NewContext();
        Assert.Equal(40, (await check.InventoryBalances.FirstAsync(b => b.Id == balanceId)).OnHand);
    }
}
