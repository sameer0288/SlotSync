using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Inventory;

namespace SlotSync.Application.Inventory;

public record StockInRequest(
    [Range(1, int.MaxValue)] int ProductId,
    [Range(1, int.MaxValue)] int LocationId,
    [Range(typeof(decimal), "0.001", "100000000")] decimal Quantity,
    [StringLength(40)] string? BatchNo,
    DateOnly? ExpiryDate,
    [Range(typeof(decimal), "0", "100000000")] decimal? UnitCost,
    [StringLength(300)] string? Note);

public record StockOutRequest(
    [Range(1, long.MaxValue)] long BalanceId,
    [Range(typeof(decimal), "0.001", "100000000")] decimal Quantity,
    [StringLength(300)] string? Note);

public record MoveStockRequest(
    [Range(1, long.MaxValue)] long BalanceId,
    [Range(1, int.MaxValue)] int ToLocationId,
    [Range(typeof(decimal), "0.001", "100000000")] decimal Quantity,
    [StringLength(300)] string? Note);

public record StockQuery(int? WarehouseId = null, int? ProductId = null, int? CategoryId = null, string? Search = null,
    string? Zone = null, bool IncludeEmpty = false, int Page = 1, int PageSize = 25);

public record BalanceDto(long Id, int ProductId, string Sku, string ProductName, UnitOfMeasure Unit, string CategoryName,
    int WarehouseId, string WarehouseCode, int LocationId, string LocationCode, string Zone, LocationType LocationType,
    string BatchNo, DateOnly? ExpiryDate, decimal OnHand, decimal Reserved, decimal Available, decimal Damaged,
    decimal ReorderLevel, DateTime LastMovementUtc);

public record MovementQuery(int? WarehouseId = null, int? ProductId = null, MovementType? Type = null, string? Search = null,
    DateTime? FromUtc = null, DateTime? ToUtc = null, int Page = 1, int PageSize = 30);

public record MovementDto(long Id, DateTime CreatedUtc, MovementType Type, int ProductId, string Sku, string ProductName,
    int WarehouseId, string WarehouseCode, string LocationCode, string BatchNo, decimal OnHandDelta, decimal ReservedDelta,
    decimal DamagedDelta, decimal OnHandAfter, decimal? UnitCost, string SourceType, string SourceId, string? Reference,
    string? Note, string? UserName);

public record ProductStockDto(int ProductId, string Sku, string Name, UnitOfMeasure Unit, decimal ReorderLevel,
    List<WarehouseStockDto> Warehouses, decimal OnHand, decimal Reserved, decimal Available, decimal Damaged);
public record WarehouseStockDto(int WarehouseId, string WarehouseCode, decimal OnHand, decimal Reserved, decimal Available, decimal Damaged);

public class InventoryService(IAppDbContext db, ICurrentUser currentUser, StockLedger ledger)
{
    // ---------------- Direct stock operations (inventory.move) ----------------

    public async Task<MovementDto> StockInAsync(StockInRequest r, string? idempotencyKey, CancellationToken ct)
    {
        if (await Replayed(idempotencyKey, ct) is { } previous) return previous;
        var loc = await LoadLocation(r.LocationId, ct);
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == r.ProductId, ct) ?? throw new NotFoundException(nameof(Product), r.ProductId);
        if (!product.IsActive) throw new DomainException($"{product.Sku} is discontinued.");
        if (loc.Type == LocationType.Quarantine) throw new DomainException("Use a stock adjustment to put goods into quarantine.");
        var batch = r.BatchNo?.Trim().ToUpperInvariant() ?? "";
        if (product.TracksExpiry && (batch == "" || r.ExpiryDate is null))
            throw new DomainException($"{product.Sku} tracks expiry: batch number and expiry date are required.");

        var tx = await db.ExecuteInTransactionAsync(ct => ledger.PostAsync(
            [new Movement(product.Id, loc.WarehouseId, loc.Id, batch, MovementType.Receipt, r.Quantity, ExpiryDate: r.ExpiryDate, UnitCost: r.UnitCost ?? product.PurchasePrice)],
            new MovementSource("StockIn", Guid.NewGuid().ToString("N")[..12], null, r.Note), ct, idempotencyKey), ct);
        return await GetMovement(tx[0].Id, ct);
    }

    public async Task<MovementDto> StockOutAsync(StockOutRequest r, string? idempotencyKey, CancellationToken ct)
    {
        if (await Replayed(idempotencyKey, ct) is { } previous) return previous;
        var b = await LoadBalance(r.BalanceId, ct);
        var tx = await db.ExecuteInTransactionAsync(ct => ledger.PostAsync(
            [new Movement(b.ProductId, b.WarehouseId, b.LocationId, b.BatchNo, MovementType.Issue, -r.Quantity)],
            new MovementSource("StockOut", Guid.NewGuid().ToString("N")[..12], null, r.Note), ct, idempotencyKey), ct);
        return await GetMovement(tx[0].Id, ct);
    }

    // Bin-to-bin inside one warehouse (e.g. putaway from the receiving dock to a storage bin).
    public async Task<MovementDto> MoveAsync(MoveStockRequest r, string? idempotencyKey, CancellationToken ct)
    {
        if (await Replayed(idempotencyKey, ct) is { } previous) return previous;
        var b = await LoadBalance(r.BalanceId, ct);
        var to = await LoadLocation(r.ToLocationId, ct);
        if (to.WarehouseId != b.WarehouseId) throw new DomainException("Use a stock transfer to move stock between warehouses.");
        if (to.Id == b.LocationId) throw new DomainException("Source and destination are the same location.");

        var source = new MovementSource("StockMove", Guid.NewGuid().ToString("N")[..12], null, r.Note);
        var txs = await db.ExecuteInTransactionAsync(ct => ledger.PostAsync(
        [
            new Movement(b.ProductId, b.WarehouseId, b.LocationId, b.BatchNo, MovementType.MoveOut, -r.Quantity),
            new Movement(b.ProductId, b.WarehouseId, to.Id, b.BatchNo, MovementType.MoveIn, r.Quantity, ExpiryDate: b.ExpiryDate),
        ], source, ct, idempotencyKey), ct);
        return await GetMovement(txs.First(t => t.Type == MovementType.MoveIn).Id, ct);
    }

    // ---------------- Queries (inventory.view, warehouse-scoped) ----------------

    public Task<PagedResult<BalanceDto>> StockAsync(StockQuery q, CancellationToken ct)
    {
        var query = Scope(db.InventoryBalances.AsNoTracking(), b => b.WarehouseId);
        if (!q.IncludeEmpty) query = query.Where(b => b.OnHand != 0 || b.Damaged != 0 || b.Reserved != 0);
        if (q.WarehouseId is not null) query = query.Where(b => b.WarehouseId == q.WarehouseId);
        if (q.ProductId is not null) query = query.Where(b => b.ProductId == q.ProductId);
        if (q.CategoryId is not null) query = query.Where(b => b.Product.CategoryId == q.CategoryId);
        if (!string.IsNullOrWhiteSpace(q.Zone)) query = query.Where(b => b.Location.Zone == q.Zone);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var s = q.Search.Trim();
            query = query.Where(b => b.Product.Sku == s.ToUpper() || b.Product.Barcode == s || b.Product.Name.Contains(s) || b.BatchNo == s.ToUpper());
        }
        return query.OrderBy(b => b.Product.Sku).ThenBy(b => b.Location.Code).ThenBy(b => b.BatchNo)
            .Select(b => new BalanceDto(b.Id, b.ProductId, b.Product.Sku, b.Product.Name, b.Product.Unit, b.Product.Category.Name,
                b.WarehouseId, db.Warehouses.Where(w => w.Id == b.WarehouseId).Select(w => w.Code).First(),
                b.LocationId, b.Location.Code, b.Location.Zone, b.Location.Type, b.BatchNo, b.ExpiryDate,
                b.OnHand, b.Reserved, b.OnHand - b.Reserved, b.Damaged, b.Product.ReorderLevel, b.LastMovementUtc))
            .ToPagedAsync(q.Page, q.PageSize, ct);
    }

    // Totals per warehouse for one product. Few rows per product, so summing in memory is cheap and portable.
    public async Task<ProductStockDto> ProductStockAsync(int productId, CancellationToken ct)
    {
        var p = await db.Products.AsNoTracking().Where(x => x.Id == productId)
                    .Select(x => new { x.Id, x.Sku, x.Name, x.Unit, x.ReorderLevel }).FirstOrDefaultAsync(ct)
                ?? throw new NotFoundException(nameof(Product), productId);
        var rows = await Scope(db.InventoryBalances.AsNoTracking(), b => b.WarehouseId).Where(b => b.ProductId == productId)
            .Select(b => new { b.WarehouseId, b.OnHand, b.Reserved, b.Damaged }).ToListAsync(ct);
        var codes = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Code, ct);
        var perWarehouse = rows.GroupBy(r => r.WarehouseId).Select(g => new WarehouseStockDto(g.Key, codes[g.Key],
            g.Sum(x => x.OnHand), g.Sum(x => x.Reserved), g.Sum(x => x.OnHand - x.Reserved), g.Sum(x => x.Damaged))).OrderBy(w => w.WarehouseCode).ToList();
        return new ProductStockDto(p.Id, p.Sku, p.Name, p.Unit, p.ReorderLevel, perWarehouse,
            perWarehouse.Sum(w => w.OnHand), perWarehouse.Sum(w => w.Reserved), perWarehouse.Sum(w => w.Available), perWarehouse.Sum(w => w.Damaged));
    }

    public Task<PagedResult<MovementDto>> MovementsAsync(MovementQuery q, CancellationToken ct)
    {
        var query = Scope(db.InventoryTransactions.AsNoTracking(), t => t.WarehouseId);
        if (q.WarehouseId is not null) query = query.Where(t => t.WarehouseId == q.WarehouseId);
        if (q.ProductId is not null) query = query.Where(t => t.ProductId == q.ProductId);
        if (q.Type is not null) query = query.Where(t => t.Type == q.Type);
        if (q.FromUtc is not null) { var from = Clock.AsUtc(q.FromUtc.Value); query = query.Where(t => t.CreatedUtc >= from); }
        if (q.ToUtc is not null) { var to = Clock.AsUtc(q.ToUtc.Value); query = query.Where(t => t.CreatedUtc < to); }
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var s = q.Search.Trim();
            query = query.Where(t => t.Product.Sku == s.ToUpper() || t.Reference == s.ToUpper() || t.Product.Name.Contains(s));
        }
        return query.OrderByDescending(t => t.Id).Select(MovementProjection).ToPagedAsync(q.Page, q.PageSize, ct);
    }

    // ---------------- helpers ----------------

    private IQueryable<T> Scope<T>(IQueryable<T> q, System.Linq.Expressions.Expression<Func<T, int>> warehouseOf)
    {
        if (currentUser.AllowedWarehouses() is not { } ids) return q;
        // Build "x => ids.Contains(warehouseOf(x))" so it translates to SQL IN (...).
        var p = warehouseOf.Parameters[0];
        var contains = System.Linq.Expressions.Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(int)],
            System.Linq.Expressions.Expression.Constant(ids.ToList()), warehouseOf.Body);
        return q.Where(System.Linq.Expressions.Expression.Lambda<Func<T, bool>>(contains, p));
    }

    private async Task<WarehouseLocation> LoadLocation(int id, CancellationToken ct)
    {
        var loc = await db.WarehouseLocations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException(nameof(WarehouseLocation), id);
        currentUser.EnsureWarehouse(loc.WarehouseId);
        if (!loc.IsActive) throw new DomainException($"Location {loc.Code} is inactive.");
        return loc;
    }

    private async Task<InventoryBalance> LoadBalance(long id, CancellationToken ct)
    {
        var b = await db.InventoryBalances.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Stock", id);
        currentUser.EnsureWarehouse(b.WarehouseId);
        return b;
    }

    private async Task<MovementDto?> Replayed(string? key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var id = await db.InventoryTransactions.Where(t => t.IdempotencyKey == key).Select(t => (long?)t.Id).FirstOrDefaultAsync(ct);
        if (id is null) return null;
        // A move posts two rows; the key sits on the first (MoveIn sorts after MoveOut only by location), so return the inbound leg when present.
        var sourceId = await db.InventoryTransactions.Where(t => t.Id == id).Select(t => t.SourceId).FirstAsync(ct);
        var inbound = await db.InventoryTransactions.Where(t => t.SourceId == sourceId && t.Type == MovementType.MoveIn).Select(t => (long?)t.Id).FirstOrDefaultAsync(ct);
        return await GetMovement(inbound ?? id.Value, ct);
    }

    internal Task<MovementDto> GetMovement(long id, CancellationToken ct) =>
        db.InventoryTransactions.AsNoTracking().Where(t => t.Id == id).Select(MovementProjection).FirstAsync(ct);

    private System.Linq.Expressions.Expression<Func<InventoryTransaction, MovementDto>> MovementProjection => t => new MovementDto(
        t.Id, t.CreatedUtc, t.Type, t.ProductId, t.Product.Sku, t.Product.Name, t.WarehouseId,
        db.Warehouses.Where(w => w.Id == t.WarehouseId).Select(w => w.Code).First(),
        t.Location.Code, t.BatchNo, t.OnHandDelta, t.ReservedDelta, t.DamagedDelta, t.OnHandAfter, t.UnitCost,
        t.SourceType, t.SourceId, t.Reference, t.Note,
        db.Users.Where(u => u.Id == t.UserId).Select(u => u.FullName).FirstOrDefault());
}
