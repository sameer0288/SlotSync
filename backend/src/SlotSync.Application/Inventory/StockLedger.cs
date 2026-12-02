using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Inventory;

namespace SlotSync.Application.Inventory;

/// <summary>One change to one balance. Deltas are signed; the ledger refuses anything that would go negative.</summary>
public record Movement(
    int ProductId, int WarehouseId, int LocationId, string BatchNo, MovementType Type,
    decimal OnHand, decimal Reserved = 0, decimal Damaged = 0, DateOnly? ExpiryDate = null, decimal? UnitCost = null);

public record MovementSource(string Type, string Id, string? Reference = null, string? Note = null);

/// <summary>
/// The ONLY writer of stock. Must run inside db.ExecuteInTransactionAsync so all movements of one business
/// operation (e.g. both legs of a transfer) commit or roll back together.
///
/// Concurrency: each balance change is ONE conditional statement:
///   UPDATE InventoryBalances SET OnHand = OnHand + @d ... WHERE Id = @id AND OnHand + @d >= 0 AND (OnHand + @d) - (Reserved + @r) >= 0 ...
/// SQL Server row-locks the balance for the statement and checks the condition on the CURRENT row, so two
/// parallel stock-outs can never both take the last unit: one updates 1 row, the other 0 rows -> 409.
/// No read-check-write window exists, so no SERIALIZABLE isolation or retry loop is needed.
///
/// Deadlocks: movements are applied in a fixed order (location, product, batch). Two transfers in opposite
/// directions therefore lock balances in the same order and cannot deadlock each other.
/// </summary>
public class StockLedger(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    public async Task<List<InventoryTransaction>> PostAsync(IEnumerable<Movement> movements, MovementSource source, CancellationToken ct,
        string? idempotencyKey = null)
    {
        var now = clock.UtcNow();
        var posted = new List<InventoryTransaction>();
        var first = true;
        foreach (var m in movements.OrderBy(m => m.LocationId).ThenBy(m => m.ProductId).ThenBy(m => m.BatchNo, StringComparer.Ordinal))
        {
            if (m.OnHand == 0 && m.Reserved == 0 && m.Damaged == 0) continue;
            var balanceId = await FindOrCreateBalance(m, now, ct);

            var (dOn, dRes, dDmg) = (m.OnHand, m.Reserved, m.Damaged);
            var updated = await db.InventoryBalances
                .Where(b => b.Id == balanceId
                            && b.OnHand + dOn >= 0 && b.Reserved + dRes >= 0 && b.Damaged + dDmg >= 0
                            && b.OnHand + dOn - (b.Reserved + dRes) >= 0)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(b => b.OnHand, b => b.OnHand + dOn)
                    .SetProperty(b => b.Reserved, b => b.Reserved + dRes)
                    .SetProperty(b => b.Damaged, b => b.Damaged + dDmg)
                    .SetProperty(b => b.LastMovementUtc, now), ct);
            if (updated == 0) throw await InsufficientStock(m, ct);

            // Read back inside the same transaction: we hold the row lock, so these are exactly the values we produced.
            var after = await db.InventoryBalances.AsNoTracking().Where(b => b.Id == balanceId)
                .Select(b => new { b.OnHand, b.Reserved, b.Damaged }).FirstAsync(ct);

            var tx = new InventoryTransaction
            {
                BalanceId = balanceId, ProductId = m.ProductId, WarehouseId = m.WarehouseId, LocationId = m.LocationId,
                BatchNo = m.BatchNo, Type = m.Type, OnHandDelta = dOn, ReservedDelta = dRes, DamagedDelta = dDmg,
                OnHandAfter = after.OnHand, ReservedAfter = after.Reserved, DamagedAfter = after.Damaged, UnitCost = m.UnitCost,
                SourceType = source.Type, SourceId = source.Id, Reference = source.Reference, Note = source.Note,
                IdempotencyKey = first ? idempotencyKey : null, UserId = currentUser.UserId, CreatedUtc = now,
            };
            first = false;
            db.InventoryTransactions.Add(tx);
            posted.Add(tx);
        }
        await db.SaveChangesAsync(ct);
        return posted;
    }

    private async Task<long> FindOrCreateBalance(Movement m, DateTime now, CancellationToken ct)
    {
        var id = await BalanceIdAsync(m, ct);
        if (id is not null)
        {
            if (m.ExpiryDate is { } exp && m.OnHand > 0)
            {
                var existing = await db.InventoryBalances.Where(b => b.Id == id).Select(b => b.ExpiryDate).FirstAsync(ct);
                if (existing is not null && existing != exp)
                    throw new DomainException($"Batch {m.BatchNo} already exists with expiry {existing:yyyy-MM-dd}.");
            }
            return id.Value;
        }
        if (m.OnHand < 0 || m.Reserved < 0 || m.Damaged < 0) throw await InsufficientStock(m, ct);

        var balance = new InventoryBalance
        {
            ProductId = m.ProductId, WarehouseId = m.WarehouseId, LocationId = m.LocationId, BatchNo = m.BatchNo,
            ExpiryDate = m.ExpiryDate, LastMovementUtc = now,
        };
        db.InventoryBalances.Add(balance);
        try
        {
            await db.SaveChangesAsync(ct);
            // Stop tracking: quantities are changed by ExecuteUpdate (bypasses the change tracker), so a tracked copy
            // would be stale and EF's identity map would hand that stale copy to later queries in this request.
            Detach(balance);
            return balance.Id;
        }
        catch (DbUpdateException)
        {
            // Someone created the same (product, location, batch) balance a moment ago: use theirs.
            Detach(balance);
            return await BalanceIdAsync(m, ct) ?? throw new ConflictException("Stock record changed concurrently. Please retry.");
        }
    }

    private void Detach(InventoryBalance balance) =>
        db.ChangeTracker.Entries<InventoryBalance>().Where(e => e.Entity == balance).ToList().ForEach(e => e.State = EntityState.Detached);

    private Task<long?> BalanceIdAsync(Movement m, CancellationToken ct) =>
        db.InventoryBalances.Where(b => b.ProductId == m.ProductId && b.LocationId == m.LocationId && b.BatchNo == m.BatchNo)
            .Select(b => (long?)b.Id).FirstOrDefaultAsync(ct);

    private async Task<ConflictException> InsufficientStock(Movement m, CancellationToken ct)
    {
        var info = await db.Products.Where(p => p.Id == m.ProductId).Select(p => p.Sku).FirstOrDefaultAsync(ct);
        var loc = await db.WarehouseLocations.Where(l => l.Id == m.LocationId).Select(l => l.Code).FirstOrDefaultAsync(ct);
        var batch = m.BatchNo == "" ? "" : $" batch {m.BatchNo}";
        var what = m.Reserved > 0 ? "available (unreserved)" : m.Damaged < 0 ? "damaged" : m.Reserved < 0 ? "reserved" : "available";
        return new ConflictException($"Not enough {what} stock of {info} at {loc}{batch}.");
    }

    /// <summary>
    /// Reserve quantity for an order from the oldest-expiring stock first (FEFO), across bins of one warehouse.
    /// Returns the allocations so they can be released or picked later.
    /// </summary>
    public async Task<List<InventoryTransaction>> ReserveAsync(int warehouseId, int productId, decimal quantity, MovementSource source, CancellationToken ct)
    {
        if (quantity <= 0) throw new DomainException("Quantity must be positive.");
        var candidates = await db.InventoryBalances.AsNoTracking()
            .Where(b => b.WarehouseId == warehouseId && b.ProductId == productId && b.OnHand - b.Reserved > 0 && b.Location.Type == LocationType.Storage)
            .Select(b => new { b.LocationId, b.BatchNo, b.ExpiryDate, Available = b.OnHand - b.Reserved, b.Id })
            .ToListAsync(ct);
        var plan = new List<Movement>();
        var remaining = quantity;
        foreach (var c in candidates.OrderBy(c => c.ExpiryDate ?? DateOnly.MaxValue).ThenBy(c => c.Id))
        {
            if (remaining <= 0) break;
            var take = Math.Min(remaining, c.Available);
            plan.Add(new Movement(productId, warehouseId, c.LocationId, c.BatchNo, MovementType.Reserve, 0, Reserved: take));
            remaining -= take;
        }
        if (remaining > 0) throw new ConflictException($"Only {quantity - remaining} available; {quantity} requested.");
        return await PostAsync(plan, source, ct);
    }
}
