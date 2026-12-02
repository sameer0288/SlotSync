using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SlotSync.Application.Inventory;
using SlotSync.Domain.Access;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Inventory;
using SlotSync.Infrastructure.Persistence;

namespace SlotSync.UnitTests;

public class PurchaseMathTests
{
    [Theory] // qty, price, GST% -> subtotal, tax (rounded per line, half away from zero)
    [InlineData(3, 33.33, 18, 99.99, 18.00)]
    [InlineData(1, 0.05, 5, 0.05, 0.00)]      // 0.0025 rounds to 0.00
    [InlineData(1, 0.10, 5, 0.10, 0.01)]      // 0.005 rounds AWAY from zero to 0.01 (banker's rounding would give 0.00)
    [InlineData(2.5, 120, 12, 300, 36)]       // fractional quantity (kg)
    public void Line_totals_round_per_line(decimal qty, decimal price, decimal gst, decimal subtotal, decimal tax)
    {
        var (s, t, total) = PurchaseMath.Line(qty, price, gst);
        Assert.Equal((subtotal, tax, subtotal + tax), (s, t, total));
    }

    [Fact]
    public void Zero_quantity_is_rejected() => Assert.Throws<DomainException>(() => PurchaseMath.Line(0, 10, 18));
}

public sealed class PurchasingTests : IDisposable
{
    private static readonly string[] Buyer = [Permissions.PurchaseView, Permissions.PurchaseCreate, Permissions.PurchaseApprove, Permissions.GoodsReceiptCreate, Permissions.WarehouseAll];

    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly AppDbContext _db;
    private readonly FixedClock _clock = new(new DateTime(2026, 12, 7, 6, 0, 0, DateTimeKind.Utc));
    private readonly TestUser _buyer, _manager;
    private readonly int _supplier, _wh, _dock, _quarantine, _rice, _milk;

    public PurchasingTests()
    {
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        var w = new Warehouse { Code = "PNQ-01", Name = "Pune DC", Address = "x", City = new City { Name = "Pune", Country = "India" } };
        w.Locations.AddRange([
            new WarehouseLocation { Code = "RCV-01", Zone = "DOCK", Type = LocationType.Receiving },
            new WarehouseLocation { Code = "QRN-01", Zone = "QRN", Type = LocationType.Quarantine }]);
        var cat = new ProductCategory { Name = "Grocery" };
        var rice = new Product { Sku = "RICE-1", Name = "Rice", Category = cat, PurchasePrice = 50 };
        var milk = new Product { Sku = "MILK-1", Name = "Milk", Category = cat, PurchasePrice = 20, TracksExpiry = true };
        var s = new Supplier { Code = "SUP-1", Name = "Agro Traders", Address = "x" };
        var buyer = new User { FullName = "Bina Buyer", Email = "b@x.dev" };
        var manager = new User { FullName = "Manu Manager", Email = "m@x.dev" };
        _db.AddRange(w, rice, milk, s, buyer, manager);
        _db.SaveChanges();
        (_supplier, _wh, _dock, _quarantine, _rice, _milk) = (s.Id, w.Id, w.Locations[0].Id, w.Locations[1].Id, rice.Id, milk.Id);
        _buyer = new TestUser(buyer.Id, Buyer);
        _manager = new TestUser(manager.Id, Buyer);
    }

    private PurchasingService As(TestUser u, decimal selfApprovalLimit = 50_000) =>
        new(_db, u, _clock, new StockLedger(_db, u, _clock), Options.Create(new PurchasingOptions { SelfApprovalLimit = selfApprovalLimit }));

    private static PoLineRequest L(int product, decimal qty, decimal price, decimal gst) => new(product, qty, price, gst);

    private SavePurchaseOrderRequest Order(params PoLineRequest[] lines) => new(_supplier, _wh, new DateOnly(2026, 12, 15), null, lines.ToList());

    private async Task<PurchaseOrderDto> Approved(params PoLineRequest[] lines)
    {
        var po = await As(_buyer).CreateAsync(Order(lines), default);
        po = await As(_buyer).SubmitAsync(po.Id, new(null), default);
        return await As(_manager).ApproveAsync(po.Id, new(null), default);
    }

    [Fact] // Totals come from the server, never from the client.
    public async Task Create_calculates_totals_and_starts_as_draft()
    {
        var po = await As(_buyer).CreateAsync(Order(L(_rice, 10, 52.50m, 5), L(_milk, 4, 25, 12)), default);
        Assert.Equal(PurchaseOrderStatus.Draft, po.Status);
        Assert.Equal((625m, 38.25m, 663.25m), (po.Subtotal, po.TaxTotal, po.Total)); // 525+100, 26.25+12
        Assert.StartsWith("PO-2026-", po.Number);
    }

    [Fact] // Segregation of duties above the limit; small orders can be self-approved.
    public async Task Creator_cannot_approve_own_order_above_the_limit()
    {
        var big = await As(_buyer).CreateAsync(Order(L(_rice, 1000, 60, 5)), default); // ₹63,000
        big = await As(_buyer).SubmitAsync(big.Id, new(null), default);
        await Assert.ThrowsAsync<ForbiddenException>(() => As(_buyer).ApproveAsync(big.Id, new(null), default));
        Assert.Equal(PurchaseOrderStatus.Approved, (await As(_manager).ApproveAsync(big.Id, new(null), default)).Status);

        var small = await As(_buyer).CreateAsync(Order(L(_rice, 10, 60, 5)), default);
        small = await As(_buyer).SubmitAsync(small.Id, new(null), default);
        Assert.Equal(PurchaseOrderStatus.Approved, (await As(_buyer).ApproveAsync(small.Id, new(null), default)).Status);
    }

    [Fact]
    public async Task Approved_orders_cannot_be_edited_and_rejection_needs_a_reason()
    {
        var po = await As(_buyer).CreateAsync(Order(L(_rice, 5, 50, 5)), default);
        po = await As(_buyer).SubmitAsync(po.Id, new(null), default);
        await Assert.ThrowsAsync<DomainException>(() => As(_manager).RejectAsync(po.Id, new(""), default));
        po = await As(_manager).RejectAsync(po.Id, new("Price too high"), default);
        po = await As(_buyer).UpdateAsync(po.Id, Order(L(_rice, 5, 45, 5)) with { Version = po.Version }, default); // rework
        Assert.Equal((PurchaseOrderStatus.Draft, 225m), (po.Status, po.Subtotal));
        po = await As(_buyer).SubmitAsync(po.Id, new(null), default);
        po = await As(_manager).ApproveAsync(po.Id, new(null), default);
        await Assert.ThrowsAsync<DomainException>(() => As(_buyer).UpdateAsync(po.Id, Order(L(_rice, 9, 45, 5)), default));
    }

    [Fact] // A stale screen (old version) can't act on the order.
    public async Task Stale_version_gets_409()
    {
        var po = await As(_buyer).CreateAsync(Order(L(_rice, 5, 50, 5)), default);
        await As(_buyer).SubmitAsync(po.Id, new(null), default);
        await Assert.ThrowsAsync<ConflictException>(() => As(_manager).ApproveAsync(po.Id, new(null, po.Version), default));
    }

    [Fact] // Partial delivery with breakage and a shortfall: stock, damaged stock, PO progress and missing qty all line up.
    public async Task Partial_receipt_books_good_damaged_and_missing()
    {
        var po = await Approved(L(_rice, 100, 50, 5));
        var line = (await As(_buyer).GetAsync(po.Id, default)).Lines![0];

        var grn = await As(_buyer).ReceiveAsync(new CreateGoodsReceiptRequest(po.Id, "DC-881", null,
            [new(line.Id, _dock, QuantityShipped: 60, QuantityAccepted: 55, QuantityDamaged: 3, null, null)]), null, default);

        Assert.Equal((55m, 3m, 2m), (grn.TotalAccepted, grn.TotalDamaged, grn.TotalMissing));
        var after = await As(_buyer).GetAsync(po.Id, default);
        Assert.Equal((PurchaseOrderStatus.PartiallyReceived, 55m, 45m), (after.Status, after.Lines![0].QuantityReceived, after.Lines[0].QuantityRemaining));
        Assert.Equal(55, (await _db.InventoryBalances.SingleAsync(b => b.LocationId == _dock)).OnHand);
        var q = await _db.InventoryBalances.SingleAsync(b => b.LocationId == _quarantine);
        Assert.Equal((0m, 3m), (q.OnHand, q.Damaged)); // broken units are never sellable
        Assert.Equal(50, (await _db.InventoryTransactions.SingleAsync(t => t.LocationId == _dock)).UnitCost); // cost = PO price
    }

    [Fact]
    public async Task Cannot_receive_more_than_ordered()
    {
        var po = await Approved(L(_rice, 10, 50, 5));
        var line = (await As(_buyer).GetAsync(po.Id, default)).Lines![0];
        await Assert.ThrowsAsync<DomainException>(() => As(_buyer).ReceiveAsync(new CreateGoodsReceiptRequest(po.Id, null, null,
            [new(line.Id, _dock, 11, 11, 0, null, null)]), null, default));
        Assert.False(await _db.InventoryBalances.AnyAsync());
    }

    [Fact] // Retried submit (same Idempotency-Key) returns the first GRN; stock is received once.
    public async Task Goods_receipt_is_idempotent()
    {
        var po = await Approved(L(_rice, 10, 50, 5));
        var line = (await As(_buyer).GetAsync(po.Id, default)).Lines![0];
        var req = new CreateGoodsReceiptRequest(po.Id, null, null, [new(line.Id, _dock, 4, 4, 0, null, null)]);
        var a = await As(_buyer).ReceiveAsync(req, "grn-key", default);
        var b = await As(_buyer).ReceiveAsync(req, "grn-key", default);
        Assert.Equal(a.Id, b.Id);
        Assert.Equal(4, (await _db.InventoryBalances.SingleAsync()).OnHand);
    }

    [Fact] // Full receipt completes the PO and marks the supplier's in-transit shipment as delivered.
    public async Task Full_receipt_completes_order_and_closes_inbound_shipment()
    {
        var po = await Approved(L(_milk, 6, 20, 5));
        var shipments = new ShipmentService(_db, _buyer, _clock);
        var shp = await shipments.CreateInboundAsync(po.Id, new CreateInboundShipmentRequest("BlueDart", "BD123", _clock.Now.AddDays(2), null), default);
        Assert.Equal(ShipmentStatus.InTransit, shp.Status);
        var line = (await As(_buyer).GetAsync(po.Id, default)).Lines![0];

        await Assert.ThrowsAsync<DomainException>(() => As(_buyer).ReceiveAsync(new CreateGoodsReceiptRequest(po.Id, null, null,
            [new(line.Id, _dock, 6, 6, 0, null, null)]), null, default)); // milk needs batch + expiry
        await As(_buyer).ReceiveAsync(new CreateGoodsReceiptRequest(po.Id, null, null,
            [new(line.Id, _dock, 6, 6, 0, "m-77", new DateOnly(2026, 12, 28))]), null, default);

        Assert.Equal(PurchaseOrderStatus.Received, (await As(_buyer).GetAsync(po.Id, default)).Status);
        var delivered = await shipments.GetAsync(shp.Id, default);
        Assert.Equal(ShipmentStatus.Delivered, delivered.Status);
        Assert.Equal([ShipmentStatus.Created, ShipmentStatus.InTransit, ShipmentStatus.Delivered], delivered.History!.Select(h => h.ToStatus));
        Assert.Equal("M-77", (await _db.InventoryBalances.SingleAsync()).BatchNo);
    }

    [Fact]
    public async Task Received_orders_cannot_be_cancelled_but_can_be_short_closed()
    {
        var po = await Approved(L(_rice, 10, 50, 5));
        var line = (await As(_buyer).GetAsync(po.Id, default)).Lines![0];
        await As(_buyer).ReceiveAsync(new CreateGoodsReceiptRequest(po.Id, null, null, [new(line.Id, _dock, 7, 7, 0, null, null)]), null, default);

        await Assert.ThrowsAsync<DomainException>(() => As(_manager).CancelAsync(po.Id, new("changed mind"), default));
        Assert.Equal(PurchaseOrderStatus.Closed, (await As(_manager).CloseAsync(po.Id, new("Supplier out of stock"), default)).Status);
    }

    [Fact] // Inbound shipment status must follow the allowed path.
    public async Task Shipment_status_transitions_are_validated()
    {
        var po = await Approved(L(_rice, 5, 50, 5));
        var svc = new ShipmentService(_db, _buyer, _clock);
        var s = await svc.CreateInboundAsync(po.Id, new CreateInboundShipmentRequest(null, null, _clock.Now.AddDays(1), null), default);
        await Assert.ThrowsAsync<DomainException>(() => svc.UpdateStatusAsync(s.Id, new(ShipmentStatus.Created, null), default));
        await Assert.ThrowsAsync<DomainException>(() => svc.UpdateStatusAsync(s.Id, new(ShipmentStatus.Exception, null), default)); // needs a note
        var ex = await svc.UpdateStatusAsync(s.Id, new(ShipmentStatus.Exception, "Truck breakdown at Lonavala"), default);
        Assert.Contains(ShipmentStatus.InTransit, ex.NextStatuses);
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }
}
