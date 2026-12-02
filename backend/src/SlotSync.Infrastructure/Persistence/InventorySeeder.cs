using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SlotSync.Application.Common;
using SlotSync.Domain.Inventory;

namespace SlotSync.Infrastructure.Persistence;

/// <summary>
/// Development-only: 90 days of realistic stock history (receipts when stock runs low, daily demand issued FEFO,
/// occasional damage) for every product in every warehouse, plus a few open documents to act on.
/// Simulated in memory and bulk-inserted (going through the ledger service row by row would take minutes);
/// a self-check asserts the ledger invariant (balance = Σ deltas) before anything is saved.
/// </summary>
public static class InventorySeeder
{
    private static readonly Dictionary<string, int> ShelfLifeDays = new()
    {
        ["Fresh Produce"] = 12, ["Dairy & Eggs"] = 21, ["Frozen Foods"] = 120, ["Grains & Pulses"] = 270, ["Spices"] = 365,
        ["Edible Oils"] = 365, ["Beverages"] = 240, ["Snacks"] = 150, ["Baby Care"] = 365,
    };

    private sealed class Lot(string batch, DateOnly? expiry) { public string Batch = batch; public DateOnly? Expiry = expiry; public decimal OnHand, Damaged; public DateTime Last; }

    public static async Task SeedAsync(AppDbContext db, DateTime nowUtc, ILogger logger, CancellationToken ct = default)
    {
        if (await db.InventoryTransactions.AnyAsync(ct) || !await db.Warehouses.AnyAsync(ct)) return;
        logger.LogInformation("Seeding 90 days of stock history...");
        var rnd = new Random(11);

        var users = await db.Users.Where(u => u.Email.EndsWith("@slotsync.dev")).ToDictionaryAsync(u => u.Email, u => u.Id, ct);
        Guid? U(string email) => users.TryGetValue(email, out var id) ? id : null;
        var warehouses = await db.Warehouses.AsNoTracking().OrderBy(w => w.Id).ToListAsync(ct);
        var storage = await db.WarehouseLocations.AsNoTracking().Where(l => l.Type == LocationType.Storage && l.IsActive)
            .GroupBy(l => l.WarehouseId).ToDictionaryAsync(g => g.Key, g => g.OrderBy(l => l.Code).ToList(), ct);
        var products = await db.Products.AsNoTracking().Where(p => p.IsActive)
            .Select(p => new { p.Id, p.ReorderLevel, p.PurchasePrice, p.TracksExpiry, Category = p.Category.Name }).OrderBy(p => p.Id).ToListAsync(ct);

        var start = DateOnly.FromDateTime(nowUtc).AddDays(-90);
        var today = DateOnly.FromDateTime(nowUtc);
        var balances = new List<(InventoryBalance Balance, Lot Lot)>();
        var ledger = new List<(InventoryTransaction Tx, Lot Lot)>();

        for (var wi = 0; wi < warehouses.Count; wi++)
        {
            var w = warehouses[wi];
            if (!storage.TryGetValue(w.Id, out var bins) || bins.Count == 0) continue;
            var coverage = wi == 0 ? 1.0 : wi == 1 ? 0.85 : 0.7; // the main DC stocks everything
            var volume = wi == 0 ? 1.0 : wi == 1 ? 0.8 : 0.6;

            foreach (var p in products)
            {
                if (rnd.NextDouble() > coverage) continue;
                var bin = bins[(p.Id * 7 + wi) % bins.Count];
                var dailyDemand = Math.Max(1m, p.ReorderLevel / 7m * (decimal)(volume * (0.5 + rnd.NextDouble())));
                var stopsReplenishingOn = rnd.NextDouble() < 0.07 ? today.AddDays(-rnd.Next(5, 20)) : DateOnly.MaxValue; // → low/out of stock
                var lots = new List<Lot>();

                Lot NewLot(DateOnly day)
                {
                    var expiry = p.TracksExpiry ? day.AddDays(ShelfLifeDays.GetValueOrDefault(p.Category, 180)) : (DateOnly?)null;
                    var lot = new Lot(p.TracksExpiry ? $"B{day:yyMMdd}{w.Code[..1]}" : "", expiry);
                    var existing = lots.FirstOrDefault(l => l.Batch == lot.Batch);
                    if (existing is not null) return existing; // non-batch products reuse their single lot
                    lots.Add(lot);
                    balances.Add((new InventoryBalance { ProductId = p.Id, WarehouseId = w.Id, LocationId = bin.Id, BatchNo = lot.Batch, ExpiryDate = expiry }, lot));
                    return lot;
                }

                void Post(Lot lot, DateTime at, MovementType type, decimal dOn, decimal dDmg, Guid? user, string? note, decimal? cost = null)
                {
                    lot.OnHand += dOn;
                    lot.Damaged += dDmg;
                    lot.Last = at;
                    ledger.Add((new InventoryTransaction
                    {
                        ProductId = p.Id, WarehouseId = w.Id, LocationId = bin.Id, BatchNo = lot.Batch, Type = type,
                        OnHandDelta = dOn, DamagedDelta = dDmg, OnHandAfter = lot.OnHand, DamagedAfter = lot.Damaged, UnitCost = cost,
                        SourceType = "Seed", SourceId = $"{w.Code}-{p.Id}", Note = note, UserId = user, CreatedUtc = at,
                    }, lot));
                }

                decimal Total() => lots.Sum(l => l.OnHand);

                for (var day = start; day <= today; day = day.AddDays(1))
                {
                    var morning = day.ToDateTime(new TimeOnly(3, 30), DateTimeKind.Utc).AddMinutes(rnd.Next(0, 180)); // 09:00-12:00 IST
                    if (morning > nowUtc) break;

                    // Replenish: first day, or when stock falls below the reorder level (supplier delivers next morning).
                    if (day == start || (Total() < p.ReorderLevel && day < stopsReplenishingOn && rnd.NextDouble() < 0.6))
                    {
                        var qty = Math.Round(p.ReorderLevel * (day == start ? 4 : 3) * (decimal)(0.8 + rnd.NextDouble() * 0.4));
                        var cost = decimal.Round(p.PurchasePrice * (decimal)(0.95 + rnd.NextDouble() * 0.1), 2);
                        Post(NewLot(day), morning, MovementType.Receipt, qty, 0, U("warehouse@slotsync.dev"), "Supplier delivery", cost);
                    }

                    // Demand every other day (keeps the ledger a realistic size), issued first-expiry-first-out.
                    if (day.DayNumber % 2 == 0 || day == today) continue;
                    var afternoon = morning.AddHours(4 + rnd.Next(0, 4));
                    if (afternoon > nowUtc) continue;
                    var demand = Math.Round(dailyDemand * 2 * (decimal)(0.4 + rnd.NextDouble() * 1.2));
                    foreach (var lot in lots.Where(l => l.OnHand > 0).OrderBy(l => l.Expiry ?? DateOnly.MaxValue).ToList())
                    {
                        if (demand <= 0) break;
                        var take = Math.Min(demand, lot.OnHand);
                        Post(lot, afternoon, MovementType.Issue, -take, 0, U("staff@slotsync.dev"), "Order picking");
                        demand -= take;
                    }

                    // Occasional breakage found while picking.
                    if (rnd.NextDouble() < 0.02 && lots.FirstOrDefault(l => l.OnHand >= 2) is { } broken)
                        Post(broken, afternoon.AddMinutes(10), MovementType.Damage, -1, 1, U("staff@slotsync.dev"), "Damaged while picking");
                }
            }
        }

        // Self-check: every simulated lot equals the sum of its ledger rows.
        var byLot = ledger.ToLookup(x => x.Lot, x => x.Tx);
        foreach (var (b, lot) in balances)
        {
            var rows = byLot[lot].ToList();
            if (rows.Sum(t => t.OnHandDelta) != lot.OnHand || rows.Sum(t => t.DamagedDelta) != lot.Damaged || lot.OnHand < 0)
                throw new InvalidOperationException("Inventory seed broke the ledger invariant.");
            (b.OnHand, b.Damaged, b.LastMovementUtc) = (lot.OnHand, lot.Damaged, lot.Last);
        }

        db.ChangeTracker.AutoDetectChangesEnabled = false;
        db.InventoryBalances.AddRange(balances.Select(x => x.Balance));
        await db.SaveChangesAsync(ct);
        var idOf = balances.ToDictionary(x => x.Lot, x => x.Balance.Id);
        db.ChangeTracker.Clear();

        foreach (var chunk in ledger.OrderBy(x => x.Tx.CreatedUtc).Chunk(5000))
        {
            foreach (var (tx, lot) in chunk) tx.BalanceId = idOf[lot];
            db.InventoryTransactions.AddRange(chunk.Select(x => x.Tx));
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        db.ChangeTracker.AutoDetectChangesEnabled = true;

        await SeedOpenDocumentsAsync(db, nowUtc, U("inventory@slotsync.dev"), U("warehouse@slotsync.dev"), ct);
        logger.LogInformation("Seeded {Balances} stock balances and {Rows} ledger rows", balances.Count, ledger.Count);
    }

    // Something to act on in the UI: adjustments awaiting approval, a requested transfer, an open count.
    private static async Task SeedOpenDocumentsAsync(AppDbContext db, DateTime nowUtc, Guid? requester, Guid? manager, CancellationToken ct)
    {
        if (requester is null || manager is null) return;
        var blr = await db.Warehouses.Where(w => w.Code == "BLR-01").Select(w => (int?)w.Id).FirstOrDefaultAsync(ct);
        var bom = await db.Warehouses.Where(w => w.Code == "BOM-01").Select(w => (int?)w.Id).FirstOrDefaultAsync(ct);
        if (blr is null || bom is null) return;
        var stocked = await db.InventoryBalances.AsNoTracking().Where(b => b.WarehouseId == blr && b.OnHand >= 20)
            .OrderBy(b => b.Id).Take(6).ToListAsync(ct);
        if (stocked.Count < 6) return;
        var year = nowUtc.Year;

        foreach (var (reason, b, qty, note) in new[]
                 {
                     (AdjustmentReason.Damaged, stocked[0], -3m, "Crushed cartons found during putaway"),
                     (AdjustmentReason.Lost, stocked[1], -2m, "Missing after cycle check"),
                     (AdjustmentReason.Found, stocked[2], 4m, "Extra units found behind rack"),
                 })
            db.StockAdjustments.Add(new StockAdjustment
            {
                Number = await DocumentNumbers.NextAsync(db, "ADJ", year, ct), WarehouseId = blr.Value, Reason = reason, Note = note,
                Status = AdjustmentStatus.PendingApproval, RequestedById = requester.Value, RequestedUtc = nowUtc.AddHours(-reason.GetHashCode() % 5 - 1),
                Lines = [new StockAdjustmentLine { ProductId = b.ProductId, LocationId = b.LocationId, BatchNo = b.BatchNo, QuantityChange = qty }],
            });

        db.StockTransfers.Add(new StockTransfer
        {
            Number = await DocumentNumbers.NextAsync(db, "TRF", year, ct), FromWarehouseId = blr.Value, ToWarehouseId = bom.Value,
            Status = TransferStatus.Requested, Note = "Rebalance fast movers to Mumbai", CreatedById = manager.Value, CreatedUtc = nowUtc.AddHours(-3),
            Lines = stocked.Skip(3).Take(2).Select(b => new StockTransferLine
                { ProductId = b.ProductId, FromLocationId = b.LocationId, BatchNo = b.BatchNo, ExpiryDate = b.ExpiryDate, Quantity = 5 }).ToList(),
        });
        await db.SaveChangesAsync(ct);
    }
}
