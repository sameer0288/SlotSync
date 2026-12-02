using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Inventory;
using SlotSync.Domain.Access;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Inventory;
using SlotSync.Infrastructure.Persistence;

namespace SlotSync.UnitTests;

/// <summary>Stock ledger + documents against EF Core on SQLite (real SQL, real transactions, no server).</summary>
public sealed class InventoryTests : IDisposable
{
    private static readonly string[] AllInventory =
    [
        Permissions.InventoryView, Permissions.InventoryMove, Permissions.InventoryAdjust, Permissions.InventoryApprove,
        Permissions.InventoryTransfer, Permissions.InventoryReconcile, Permissions.WarehouseAll,
    ];

    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly AppDbContext _db;
    private readonly FixedClock _clock = new(new DateTime(2026, 12, 7, 6, 0, 0, DateTimeKind.Utc));
    private readonly TestUser _alice;   // requester / operator
    private readonly TestUser _bob;     // approver
    private readonly int _wh1, _wh2, _binA, _binB, _rcv, _bin2;
    private readonly int _rice, _milk;  // milk tracks expiry

    public InventoryTests()
    {
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();

        var city = new City { Name = "Pune", Country = "India" };
        var w1 = new Warehouse { Code = "PNQ-01", Name = "Pune DC", Address = "x", City = city };
        var w2 = new Warehouse { Code = "PNQ-02", Name = "Pune DC 2", Address = "x", City = city };
        w1.Locations.AddRange([
            new WarehouseLocation { Code = "A-01-01", Zone = "A", CapacityUnits = 100 },
            new WarehouseLocation { Code = "A-01-02", Zone = "A", CapacityUnits = 100 },
            new WarehouseLocation { Code = "RCV-01", Zone = "DOCK", Type = LocationType.Receiving, CapacityUnits = 100 }]);
        w2.Locations.Add(new WarehouseLocation { Code = "B-01-01", Zone = "B", CapacityUnits = 100 });
        var cat = new ProductCategory { Name = "Grocery" };
        var rice = new Product { Sku = "RICE-1", Name = "Rice", Category = cat, PurchasePrice = 50, SellingPrice = 70 };
        var milk = new Product { Sku = "MILK-1", Name = "Milk", Category = cat, PurchasePrice = 20, SellingPrice = 28, TracksExpiry = true };
        var alice = new User { FullName = "Alice", Email = "a@x.dev" };
        var bob = new User { FullName = "Bob", Email = "b@x.dev" };
        _db.AddRange(w1, w2, rice, milk, alice, bob);
        _db.SaveChanges();

        (_wh1, _wh2, _rice, _milk) = (w1.Id, w2.Id, rice.Id, milk.Id);
        (_binA, _binB, _rcv) = (w1.Locations[0].Id, w1.Locations[1].Id, w1.Locations[2].Id);
        _bin2 = w2.Locations[0].Id;
        _alice = new TestUser(alice.Id, AllInventory);
        _bob = new TestUser(bob.Id, AllInventory);
    }

    private (InventoryService Inv, StockDocumentService Docs, StockLedger Ledger) As(TestUser u)
    {
        var ledger = new StockLedger(_db, u, _clock);
        return (new InventoryService(_db, u, ledger), new StockDocumentService(_db, u, _clock, ledger), ledger);
    }

    private async Task<long> StockIn(int product, int location, decimal qty, string? batch = null, DateOnly? expiry = null) =>
        (await As(_alice).Inv.StockInAsync(new StockInRequest(product, location, qty, batch, expiry, null, null), null, default)).Id is var txId
            ? await _db.InventoryTransactions.Where(t => t.Id == txId).Select(t => t.BalanceId).FirstAsync()
            : 0;

    private Task<InventoryBalance> Balance(long id) => _db.InventoryBalances.AsNoTracking().FirstAsync(b => b.Id == id);

    [Fact]
    public async Task Stock_in_and_out_update_balance_and_write_ledger_with_after_values()
    {
        var b = await StockIn(_rice, _binA, 10);
        var outTx = await As(_alice).Inv.StockOutAsync(new StockOutRequest(b, 4, "sold"), null, default);

        Assert.Equal(-4, outTx.OnHandDelta);
        Assert.Equal(6, outTx.OnHandAfter);
        Assert.Equal(6, (await Balance(b)).OnHand);
    }

    [Fact] // The core promise: stock never goes negative; a failed request changes nothing.
    public async Task Cannot_issue_more_than_available()
    {
        var b = await StockIn(_rice, _binA, 5);
        await Assert.ThrowsAsync<ConflictException>(() => As(_alice).Inv.StockOutAsync(new StockOutRequest(b, 6, null), null, default));
        Assert.Equal(5, (await Balance(b)).OnHand);
        Assert.Equal(1, await _db.InventoryTransactions.CountAsync(t => t.BalanceId == b)); // only the receipt
    }

    [Fact] // Reserved stock belongs to an order: it can't be issued to someone else.
    public async Task Reserved_stock_cannot_be_issued()
    {
        var b = await StockIn(_rice, _binA, 10);
        await _db.ExecuteInTransactionAsync(ct => As(_alice).Ledger.ReserveAsync(_wh1, _rice, 8, new("SalesOrder", "SO-1"), ct), default);

        await Assert.ThrowsAsync<ConflictException>(() => As(_alice).Inv.StockOutAsync(new StockOutRequest(b, 3, null), null, default));
        await As(_alice).Inv.StockOutAsync(new StockOutRequest(b, 2, null), null, default);
        var bal = await Balance(b);
        Assert.Equal((8m, 8m), (bal.OnHand, bal.Reserved));
    }

    [Fact] // First-expiry-first-out: the batch that expires sooner is reserved first.
    public async Task Reservation_uses_fefo()
    {
        var later = await StockIn(_milk, _binA, 5, "B-LATE", new DateOnly(2027, 3, 1));
        var sooner = await StockIn(_milk, _binB, 5, "B-SOON", new DateOnly(2026, 12, 20));

        await _db.ExecuteInTransactionAsync(ct => As(_alice).Ledger.ReserveAsync(_wh1, _milk, 7, new("SalesOrder", "SO-2"), ct), default);

        Assert.Equal(5, (await Balance(sooner)).Reserved);
        Assert.Equal(2, (await Balance(later)).Reserved);
    }

    [Fact]
    public async Task Expiry_tracked_products_need_batch_and_expiry() =>
        await Assert.ThrowsAsync<DomainException>(() => As(_alice).Inv.StockInAsync(new StockInRequest(_milk, _binA, 5, null, null, null, null), null, default));

    [Fact] // A retried request (same Idempotency-Key) must not receive the goods twice.
    public async Task Stock_in_with_same_idempotency_key_posts_once()
    {
        var req = new StockInRequest(_rice, _rcv, 12, null, null, null, null);
        var first = await As(_alice).Inv.StockInAsync(req, "key-123", default);
        var again = await As(_alice).Inv.StockInAsync(req, "key-123", default);

        Assert.Equal(first.Id, again.Id);
        Assert.Equal(12, (await _db.InventoryBalances.SingleAsync(b => b.LocationId == _rcv)).OnHand);
    }

    [Fact] // Putaway: receiving dock -> storage bin, two ledger rows, total unchanged.
    public async Task Move_between_bins_keeps_total()
    {
        var dock = await StockIn(_rice, _rcv, 20);
        await As(_alice).Inv.MoveAsync(new MoveStockRequest(dock, _binA, 15, "putaway"), null, default);

        Assert.Equal(5, (await Balance(dock)).OnHand);
        Assert.Equal(15, (await _db.InventoryBalances.SingleAsync(b => b.LocationId == _binA)).OnHand);
    }

    [Fact] // Segregation of duties + one-time posting.
    public async Task Adjustment_needs_a_different_approver_and_posts_once()
    {
        var b = await StockIn(_rice, _binA, 10);
        var adj = await As(_alice).Docs.CreateAdjustmentAsync(new CreateAdjustmentRequest(_wh1, AdjustmentReason.Lost, "missing", [new(b, -3)]), default);
        Assert.Equal(10, (await Balance(b)).OnHand); // requesting doesn't touch stock

        await Assert.ThrowsAsync<ForbiddenException>(() => As(_alice).Docs.ApproveAdjustmentAsync(adj.Id, new(null), default));
        var approved = await As(_bob).Docs.ApproveAdjustmentAsync(adj.Id, new("ok"), default);
        Assert.Equal(AdjustmentStatus.Approved, approved.Status);
        Assert.Equal(7, (await Balance(b)).OnHand);

        await Assert.ThrowsAsync<DomainException>(() => As(_bob).Docs.ApproveAdjustmentAsync(adj.Id, new(null), default));
        Assert.Equal(7, (await Balance(b)).OnHand);
    }

    [Fact] // Damaged goods leave sellable stock but stay visible as Damaged.
    public async Task Damaged_adjustment_moves_stock_to_damaged()
    {
        var b = await StockIn(_rice, _binA, 10);
        var adj = await As(_alice).Docs.CreateAdjustmentAsync(new CreateAdjustmentRequest(_wh1, AdjustmentReason.Damaged, null, [new(b, -2)]), default);
        await As(_bob).Docs.ApproveAdjustmentAsync(adj.Id, new(null), default);

        var bal = await Balance(b);
        Assert.Equal((8m, 2m), (bal.OnHand, bal.Damaged));
    }

    [Fact]
    public async Task Transfer_moves_stock_on_dispatch_and_receipt_with_shortage_recorded()
    {
        var src = await StockIn(_milk, _binA, 10, "B1", new DateOnly(2027, 1, 31));
        var t = await As(_alice).Docs.CreateTransferAsync(new CreateTransferRequest(_wh1, _wh2, null, [new(src, 6)]), default);
        Assert.Equal(10, (await Balance(src)).OnHand); // requested only

        await As(_alice).Docs.DispatchTransferAsync(t.Id, default);
        Assert.Equal(4, (await Balance(src)).OnHand); // now in transit

        var received = await As(_bob).Docs.ReceiveTransferAsync(t.Id, new ReceiveTransferRequest([new(t.Lines[0].Id, 5, _bin2)]), default);
        Assert.Equal(TransferStatus.Received, received.Status);
        var dest = await _db.InventoryBalances.SingleAsync(b => b.LocationId == _bin2);
        Assert.Equal((5m, "B1", new DateOnly(2027, 1, 31)), (dest.OnHand, dest.BatchNo, dest.ExpiryDate!.Value)); // batch + expiry travel with the goods
        Assert.Equal(5, received.Lines[0].Quantity2); // 1 unit short, recorded on the line

        await Assert.ThrowsAsync<DomainException>(() => As(_bob).Docs.ReceiveTransferAsync(t.Id, new ReceiveTransferRequest([new(t.Lines[0].Id, 5, _bin2)]), default));
    }

    [Fact] // Stock moved while counting is not lost: the count books (counted − snapshot) onto the CURRENT balance.
    public async Task Count_posts_variance_against_snapshot()
    {
        var b = await StockIn(_rice, _binA, 10);
        var count = await As(_alice).Docs.CreateCountAsync(new CreateCountRequest(_wh1, "A"), default);
        await As(_alice).Inv.StockOutAsync(new StockOutRequest(b, 2, "sold during count"), null, default); // 8 now

        var line = count.Lines!.Single();
        await As(_alice).Docs.UpdateCountAsync(count.Id, new UpdateCountRequest([new(line.Id, 9)]), default); // shelf had 9 of the snapshot 10
        var posted = await As(_alice).Docs.PostCountAsync(count.Id, default);

        Assert.Equal(StockCountStatus.Posted, posted.Status);
        Assert.Equal(7, (await Balance(b)).OnHand); // 8 − 1 variance
    }

    [Fact] // Users limited to assigned warehouses cannot move stock elsewhere (404, existence not revealed).
    public async Task Unassigned_warehouse_is_out_of_scope()
    {
        var scoped = new TestUser(_alice.UserId!.Value, Permissions.InventoryMove); // no warehouse.all, no assignments
        var inv = new InventoryService(_db, scoped, new StockLedger(_db, scoped, _clock));
        await Assert.ThrowsAsync<NotFoundException>(() => inv.StockInAsync(new StockInRequest(_rice, _binA, 1, null, null, null, null), null, default));
    }

    [Fact] // The ledger invariant: every balance equals the sum of its ledger deltas.
    public async Task Balances_always_equal_the_sum_of_the_ledger()
    {
        var b = await StockIn(_rice, _rcv, 30);
        await As(_alice).Inv.MoveAsync(new MoveStockRequest(b, _binA, 20, null), null, default);
        var binA = (await _db.InventoryBalances.SingleAsync(x => x.LocationId == _binA)).Id;
        await As(_alice).Inv.StockOutAsync(new StockOutRequest(binA, 4, null), null, default);
        var adj = await As(_alice).Docs.CreateAdjustmentAsync(new CreateAdjustmentRequest(_wh1, AdjustmentReason.Damaged, null, [new(binA, -1)]), default);
        await As(_bob).Docs.ApproveAdjustmentAsync(adj.Id, new(null), default);
        await _db.ExecuteInTransactionAsync(ct => As(_alice).Ledger.ReserveAsync(_wh1, _rice, 5, new("SalesOrder", "SO-9"), ct), default);

        foreach (var bal in await _db.InventoryBalances.AsNoTracking().ToListAsync())
        {
            var ledger = await _db.InventoryTransactions.AsNoTracking().Where(t => t.BalanceId == bal.Id).ToListAsync();
            Assert.Equal(bal.OnHand, ledger.Sum(t => t.OnHandDelta));
            Assert.Equal(bal.Reserved, ledger.Sum(t => t.ReservedDelta));
            Assert.Equal(bal.Damaged, ledger.Sum(t => t.DamagedDelta));
        }
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }
}
