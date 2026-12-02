using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SlotSync.Application.Common;
using SlotSync.Application.Inventory;
using SlotSync.Domain.Access;
using SlotSync.Domain.Inventory;

namespace SlotSync.Infrastructure.Persistence;

/// <summary>
/// Development demo data for purchasing, created THROUGH the real services (workflow rules, totals, ledger postings),
/// with a movable clock so documents get realistic past dates. Idempotent: skipped if any PO exists.
/// </summary>
public static class PurchasingSeeder
{
    private sealed class SeedClock : TimeProvider
    {
        public DateTime Now { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private sealed class SeedUser(Guid id) : ICurrentUser
    {
        public Guid? UserId => id;
        public bool Has(string permission) => true;
        public IReadOnlyCollection<int> AssignedWarehouseIds => [];
    }

    private static readonly (string Name, string City, string State)[] Suppliers =
    [
        ("Shree Ganesh Agro Traders", "Bengaluru", "29"), ("Mahalaxmi Food Products", "Mumbai", "27"), ("Annapurna Grains Pvt Ltd", "Pune", "27"),
        ("Kaveri Dairy Cooperative", "Mysuru", "29"), ("Delhi Fresh Farms", "Delhi", "07"), ("Spice Route Exports", "Kochi", "32"),
        ("Hindustan Packaging Co", "Ahmedabad", "24"), ("Sunrise Oils & Fats", "Indore", "23"), ("Coastal Frozen Foods", "Chennai", "33"),
        ("Bharat Hardware Mart", "Ludhiana", "03"), ("TechLink Electronics", "Bengaluru", "29"), ("Patel Stationery House", "Surat", "24"),
        ("Himalaya Beverages", "Dehradun", "05"), ("Green Valley Organics", "Nashik", "27"), ("Royal Snacks Industries", "Jaipur", "08"),
        ("CleanHome Products", "Hyderabad", "36"), ("Little Steps Baby Care", "Noida", "09"), ("Southern Rice Mills", "Raichur", "29"),
        ("Gujarat Salt & Spices", "Rajkot", "24"), ("Eastern Tea Estates", "Guwahati", "18"), ("Nilgiri Coffee Co", "Coimbatore", "33"),
        ("Punjab Pulses Ltd", "Amritsar", "03"), ("Metro Cartons", "Faridabad", "06"), ("Arihant Traders", "Kolkata", "19"),
        ("Vijaya Cold Chain", "Vijayawada", "37"),
    ];

    public static async Task SeedAsync(AppDbContext db, DateTime nowUtc, ILogger logger, CancellationToken ct = default)
    {
        if (await db.PurchaseOrders.AnyAsync(ct)) return;
        var users = await db.Users.Where(u => u.Email.EndsWith("@slotsync.dev")).ToDictionaryAsync(u => u.Email, u => u.Id, ct);
        if (!users.TryGetValue("purchase@slotsync.dev", out var buyerId) || !users.TryGetValue("warehouse@slotsync.dev", out var managerId)) return;
        var receiverId = users.GetValueOrDefault("staff@slotsync.dev", managerId);
        logger.LogInformation("Seeding suppliers and purchase orders through the purchasing services...");

        var rnd = new Random(23);
        if (!await db.Suppliers.AnyAsync(ct))
        {
            for (var i = 0; i < Suppliers.Length; i++)
            {
                var (name, city, state) = Suppliers[i];
                var letters = new string(name.Where(char.IsLetter).Take(5).Select(char.ToUpperInvariant).ToArray()).PadRight(5, 'X');
                db.Suppliers.Add(new Supplier
                {
                    Code = $"SUP-{i + 1:D4}", Name = name, ContactName = $"{name.Split(' ')[0]} Sales Desk", Email = $"orders@{name.Split(' ')[0].ToLowerInvariant()}.example.com",
                    Phone = $"+91 9{rnd.Next(100000000, 999999999)}", TaxId = $"{state}{letters}{rnd.Next(1000, 9999)}{(char)('A' + i % 26)}1Z{rnd.Next(0, 9)}",
                    Address = $"{rnd.Next(1, 200)}, Industrial Estate", City = city, PaymentTermsDays = new[] { 15, 30, 30, 45, 60 }[i % 5],
                    IsActive = i != 24, CreatedAtUtc = nowUtc.AddDays(-300),
                });
            }
            await db.SaveChangesAsync(ct);
        }

        var clock = new SeedClock();
        PurchasingService As(Guid user) => new(db, new SeedUser(user), clock, new StockLedger(db, new SeedUser(user), clock), Options.Create(new PurchasingOptions()));
        var shipments = new ShipmentService(db, new SeedUser(managerId), clock);

        var suppliers = await db.Suppliers.Where(s => s.IsActive).OrderBy(s => s.Id).Select(s => s.Id).ToListAsync(ct);
        var warehouses = await db.Warehouses.OrderBy(w => w.Id).Select(w => w.Id).ToListAsync(ct);
        var docks = await db.WarehouseLocations.Where(l => l.Type == LocationType.Receiving).ToDictionaryAsync(l => l.WarehouseId, l => l.Id, ct);
        var products = await db.Products.Where(p => p.IsActive).OrderBy(p => p.Id)
            .Select(p => new { p.Id, p.PurchasePrice, p.TaxRatePercent, p.ReorderLevel, p.TracksExpiry }).ToListAsync(ct);
        string[] carriers = ["BlueDart", "Delhivery", "VRL Logistics", "Gati", "Safexpress", "Own vehicle"];

        // (days ago created, days until expected, final state)
        var plan = new List<(double Created, int ExpectedIn, string State)>();
        for (var i = 0; i < 8; i++) plan.Add((45 - i * 3, 6, "received"));
        for (var i = 0; i < 3; i++) plan.Add((12 - i * 2, 5, "partial"));
        for (var i = 0; i < 4; i++) plan.Add((6 - i, i < 2 ? 3 : 6, "in-transit")); // the first two are already late
        for (var i = 0; i < 3; i++) plan.Add((3 - i, 4 + i * 2, "approved"));
        for (var i = 0; i < 3; i++) plan.Add((2 - i * 0.5, 7, "pending"));
        plan.Add((1, 8, "draft"));
        plan.Add((0.4, 9, "draft"));
        plan.Add((4, 7, "rejected"));

        for (var i = 0; i < plan.Count; i++)
        {
            var (created, expectedIn, state) = plan[i];
            clock.Now = nowUtc.AddDays(-created).Date.AddHours(5 + rnd.Next(0, 6));
            var wh = warehouses[i % warehouses.Count];
            var lines = products.OrderBy(_ => rnd.Next()).Take(rnd.Next(2, 6))
                .Select(p => new PoLineRequest(p.Id, Math.Max(10, Math.Round(p.ReorderLevel * 2)), p.PurchasePrice, p.TaxRatePercent)).ToList();
            var po = await As(buyerId).CreateAsync(new SavePurchaseOrderRequest(suppliers[i % suppliers.Count], wh,
                DateOnly.FromDateTime(clock.Now).AddDays(expectedIn), i % 3 == 0 ? "Monthly replenishment" : null, lines), ct);
            if (state == "draft") continue;

            clock.Now = clock.Now.AddHours(1);
            po = await As(buyerId).SubmitAsync(po.Id, new(null), ct);
            clock.Now = clock.Now.AddHours(3);
            if (state == "pending") continue;
            if (state == "rejected") { await As(managerId).RejectAsync(po.Id, new("Negotiate a better price with the supplier"), ct); continue; }
            po = await As(managerId).ApproveAsync(po.Id, new(null), ct);
            if (state == "approved") continue;

            clock.Now = clock.Now.AddDays(1);
            await shipments.CreateInboundAsync(po.Id, new CreateInboundShipmentRequest(carriers[i % carriers.Length], $"TRK{rnd.Next(100000, 999999)}",
                clock.Now.Date.AddDays(expectedIn - 1).AddHours(6), null), ct);
            if (state == "in-transit") continue;

            // Goods arrive: everything (received) or ~60% with a little breakage (partial).
            clock.Now = clock.Now.Date.AddDays(expectedIn - 1).AddHours(7 + rnd.Next(0, 4));
            var full = await As(buyerId).GetAsync(po.Id, ct);
            var grnLines = full.Lines!.Select(l =>
            {
                var shipped = state == "received" ? l.QuantityOrdered : Math.Round(l.QuantityOrdered * 0.6m);
                var damaged = rnd.NextDouble() < 0.25 ? Math.Min(2, shipped) : 0;
                var accepted = state == "received" ? Math.Min(shipped, l.QuantityOrdered) - damaged : shipped - damaged;
                if (state == "received") { damaged = 0; accepted = shipped; }
                var batch = l.TracksExpiry ? $"G{clock.Now:yyMMdd}{i:D2}" : null;
                DateOnly? expiry = l.TracksExpiry ? DateOnly.FromDateTime(clock.Now).AddDays(rnd.Next(30, 300)) : null;
                return new GrnLineRequest(l.Id, docks[wh], shipped, accepted, damaged, batch, expiry);
            }).ToList();
            await As(receiverId).ReceiveAsync(new CreateGoodsReceiptRequest(po.Id, $"DC/{rnd.Next(1000, 9999)}", null, grnLines), null, ct);
        }
        logger.LogInformation("Seeded {Suppliers} suppliers and {Orders} purchase orders", Suppliers.Length, plan.Count);
    }
}
