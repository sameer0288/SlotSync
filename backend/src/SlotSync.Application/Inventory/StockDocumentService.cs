using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Inventory;

namespace SlotSync.Application.Inventory;

// ---------------- DTOs ----------------
public record DocLineDto(int Id, int ProductId, string Sku, string ProductName, UnitOfMeasure Unit, int LocationId, string LocationCode,
    string BatchNo, decimal Quantity, decimal? Quantity2, int? ToLocationId, string? ToLocationCode);

public record AdjustmentLineRequest([Range(1, long.MaxValue)] long BalanceId, decimal QuantityChange);
public record CreateAdjustmentRequest(
    [Range(1, int.MaxValue)] int WarehouseId, AdjustmentReason Reason, [StringLength(500)] string? Note,
    [Required, MinLength(1), MaxLength(100)] List<AdjustmentLineRequest> Lines);
public record DecisionRequest([StringLength(500)] string? Note);
public record AdjustmentDto(Guid Id, string Number, int WarehouseId, string WarehouseCode, AdjustmentReason Reason, string? Note,
    AdjustmentStatus Status, string RequestedBy, Guid RequestedById, DateTime RequestedUtc, string? DecidedBy, DateTime? DecidedUtc,
    string? DecisionNote, List<DocLineDto> Lines);

public record TransferLineRequest([Range(1, long.MaxValue)] long BalanceId, [Range(typeof(decimal), "0.001", "100000000")] decimal Quantity);
public record CreateTransferRequest(
    [Range(1, int.MaxValue)] int FromWarehouseId, [Range(1, int.MaxValue)] int ToWarehouseId, [StringLength(500)] string? Note,
    [Required, MinLength(1), MaxLength(100)] List<TransferLineRequest> Lines);
public record ReceiveLineRequest(int LineId, [Range(typeof(decimal), "0", "100000000")] decimal QuantityReceived, [Range(1, int.MaxValue)] int ToLocationId);
public record ReceiveTransferRequest([Required, MinLength(1)] List<ReceiveLineRequest> Lines);
public record TransferDto(Guid Id, string Number, int FromWarehouseId, string FromWarehouseCode, int ToWarehouseId, string ToWarehouseCode,
    TransferStatus Status, string? Note, string CreatedBy, DateTime CreatedUtc, DateTime? DispatchedUtc, DateTime? ReceivedUtc,
    List<DocLineDto> Lines);

public record CreateCountRequest([Range(1, int.MaxValue)] int WarehouseId, [StringLength(10)] string? Zone);
public record CountLineRequest(int LineId, [Range(typeof(decimal), "0", "100000000")] decimal? CountedQuantity);
public record UpdateCountRequest([Required] List<CountLineRequest> Lines);
public record CountDto(Guid Id, string Number, int WarehouseId, string WarehouseCode, string? Zone, StockCountStatus Status,
    string CreatedBy, DateTime CreatedUtc, DateTime? PostedUtc, int LineCount, int CountedLines, int VarianceLines, List<DocLineDto>? Lines);

public record DocQuery(string? Status = null, int? WarehouseId = null, int Page = 1, int PageSize = 20);

/// <summary>
/// Stock documents. Every state change first "claims" the document with a conditional UPDATE
/// (WHERE Id = @id AND Status = @expected). If two people click Approve at the same moment, only one claim
/// succeeds; the other gets 409 and posts nothing. Claim + stock movements share one transaction.
/// </summary>
public class StockDocumentService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock, StockLedger ledger)
{
    private int Year => clock.UtcNow().Year;

    // ======================= Adjustments =======================

    public async Task<AdjustmentDto> CreateAdjustmentAsync(CreateAdjustmentRequest r, CancellationToken ct)
    {
        currentUser.EnsureWarehouse(r.WarehouseId);
        var balances = await LoadBalances(r.Lines.Select(l => l.BalanceId), r.WarehouseId, ct);
        foreach (var l in r.Lines)
        {
            if (l.QuantityChange == 0) throw new DomainException("Quantity change cannot be zero.");
            if (r.Reason is AdjustmentReason.Damaged or AdjustmentReason.Lost or AdjustmentReason.Expired && l.QuantityChange > 0)
                throw new DomainException($"A '{r.Reason}' adjustment can only remove stock (negative quantity).");
            if (r.Reason == AdjustmentReason.Found && l.QuantityChange < 0)
                throw new DomainException("A 'Found' adjustment can only add stock.");
        }
        var userId = currentUser.RequireId();
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            var adj = new StockAdjustment
            {
                Number = await DocumentNumbers.NextAsync(db, "ADJ", Year, ct), WarehouseId = r.WarehouseId, Reason = r.Reason,
                Note = r.Note?.Trim(), Status = AdjustmentStatus.PendingApproval, RequestedById = userId, RequestedUtc = clock.UtcNow(),
                Lines = r.Lines.Select(l => new StockAdjustmentLine
                {
                    ProductId = balances[l.BalanceId].ProductId, LocationId = balances[l.BalanceId].LocationId,
                    BatchNo = balances[l.BalanceId].BatchNo, QuantityChange = l.QuantityChange,
                }).ToList(),
            };
            db.StockAdjustments.Add(adj);
            db.Audit(userId, "adjustment.requested", nameof(StockAdjustment), adj.Number, clock.UtcNow(), r.Reason.ToString());
            return adj.Id;
        }, ct);
        return await GetAdjustmentAsync(id, ct);
    }

    public async Task<AdjustmentDto> ApproveAdjustmentAsync(Guid id, DecisionRequest r, CancellationToken ct)
    {
        var adj = await db.StockAdjustments.AsNoTracking().Include(a => a.Lines).FirstOrDefaultAsync(a => a.Id == id, ct)
                  ?? throw new NotFoundException(nameof(StockAdjustment), id);
        currentUser.EnsureWarehouse(adj.WarehouseId);
        if (adj.RequestedById == currentUser.UserId)
            throw new ForbiddenException("You cannot approve your own adjustment. Another approver must review it.");
        InventoryWorkflows.Adjustment.EnsureCanTransition(adj.Status, AdjustmentStatus.Approved);

        var now = clock.UtcNow();
        var userId = currentUser.RequireId();
        await db.ExecuteInTransactionAsync(async ct =>
        {
            await Claim(db.StockAdjustments.Where(a => a.Id == id && a.Status == AdjustmentStatus.PendingApproval), ct,
                s => s.SetProperty(a => a.Status, AdjustmentStatus.Approved).SetProperty(a => a.DecidedById, userId)
                      .SetProperty(a => a.DecidedUtc, now).SetProperty(a => a.DecisionNote, r.Note));
            var moves = adj.Lines.Select(l => adj.Reason == AdjustmentReason.Damaged
                // Damaged goods stay physically in the bin but leave sellable stock.
                ? new Movement(l.ProductId, adj.WarehouseId, l.LocationId, l.BatchNo, MovementType.Damage, l.QuantityChange, Damaged: -l.QuantityChange)
                : new Movement(l.ProductId, adj.WarehouseId, l.LocationId, l.BatchNo,
                    l.QuantityChange > 0 ? MovementType.AdjustmentIn : MovementType.AdjustmentOut, l.QuantityChange));
            await ledger.PostAsync(moves, new MovementSource(nameof(StockAdjustment), adj.Id.ToString(), adj.Number, adj.Reason.ToString()), ct);
            db.Audit(userId, "adjustment.approved", nameof(StockAdjustment), adj.Number, now, r.Note);
            return 0;
        }, ct);
        return await GetAdjustmentAsync(id, ct);
    }

    public async Task<AdjustmentDto> RejectAdjustmentAsync(Guid id, DecisionRequest r, CancellationToken ct)
    {
        var adj = await db.StockAdjustments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException(nameof(StockAdjustment), id);
        currentUser.EnsureWarehouse(adj.WarehouseId);
        InventoryWorkflows.Adjustment.EnsureCanTransition(adj.Status, AdjustmentStatus.Rejected);
        var (userId, now) = (currentUser.RequireId(), clock.UtcNow());
        await Claim(db.StockAdjustments.Where(a => a.Id == id && a.Status == AdjustmentStatus.PendingApproval), ct,
            s => s.SetProperty(a => a.Status, AdjustmentStatus.Rejected).SetProperty(a => a.DecidedById, userId)
                  .SetProperty(a => a.DecidedUtc, now).SetProperty(a => a.DecisionNote, r.Note));
        db.Audit(userId, "adjustment.rejected", nameof(StockAdjustment), adj.Number, now, r.Note);
        await db.SaveChangesAsync(ct);
        return await GetAdjustmentAsync(id, ct);
    }

    public Task<PagedResult<AdjustmentDto>> AdjustmentsAsync(DocQuery q, CancellationToken ct)
    {
        var query = db.StockAdjustments.AsNoTracking();
        if (currentUser.AllowedWarehouses() is { } ids) query = query.Where(a => ids.Contains(a.WarehouseId));
        if (q.WarehouseId is not null) query = query.Where(a => a.WarehouseId == q.WarehouseId);
        if (Enum.TryParse<AdjustmentStatus>(q.Status, true, out var st)) query = query.Where(a => a.Status == st);
        return query.OrderByDescending(a => a.RequestedUtc).Select(AdjustmentProjection(withLines: false)).ToPagedAsync(q.Page, q.PageSize, ct);
    }

    public async Task<AdjustmentDto> GetAdjustmentAsync(Guid id, CancellationToken ct)
    {
        var dto = await db.StockAdjustments.AsNoTracking().Where(a => a.Id == id).Select(AdjustmentProjection(withLines: true)).FirstOrDefaultAsync(ct)
                  ?? throw new NotFoundException(nameof(StockAdjustment), id);
        currentUser.EnsureWarehouse(dto.WarehouseId);
        return dto;
    }

    // ======================= Transfers =======================

    public async Task<TransferDto> CreateTransferAsync(CreateTransferRequest r, CancellationToken ct)
    {
        if (r.FromWarehouseId == r.ToWarehouseId) throw new DomainException("Source and destination warehouse must differ. Use a stock move inside one warehouse.");
        currentUser.EnsureWarehouse(r.FromWarehouseId);
        if (!await db.Warehouses.AnyAsync(w => w.Id == r.ToWarehouseId && w.IsActive, ct)) throw new DomainException("Destination warehouse is unknown or inactive.");
        var balances = await LoadBalances(r.Lines.Select(l => l.BalanceId), r.FromWarehouseId, ct);
        foreach (var l in r.Lines)
            if (l.Quantity > balances[l.BalanceId].OnHand - balances[l.BalanceId].Reserved)
                throw new ConflictException($"Only {balances[l.BalanceId].OnHand - balances[l.BalanceId].Reserved} available at the selected location.");

        var userId = currentUser.RequireId();
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            var t = new StockTransfer
            {
                Number = await DocumentNumbers.NextAsync(db, "TRF", Year, ct), FromWarehouseId = r.FromWarehouseId, ToWarehouseId = r.ToWarehouseId,
                Status = TransferStatus.Requested, Note = r.Note?.Trim(), CreatedById = userId, CreatedUtc = clock.UtcNow(),
                Lines = r.Lines.Select(l => new StockTransferLine
                {
                    ProductId = balances[l.BalanceId].ProductId, FromLocationId = balances[l.BalanceId].LocationId,
                    BatchNo = balances[l.BalanceId].BatchNo, ExpiryDate = balances[l.BalanceId].ExpiryDate, Quantity = l.Quantity,
                }).ToList(),
            };
            db.StockTransfers.Add(t);
            db.Audit(userId, "transfer.requested", nameof(StockTransfer), t.Number, clock.UtcNow());
            return t.Id;
        }, ct);
        return await GetTransferAsync(id, ct);
    }

    public async Task<TransferDto> DispatchTransferAsync(Guid id, CancellationToken ct)
    {
        var t = await LoadTransfer(id, ct);
        currentUser.EnsureWarehouse(t.FromWarehouseId);
        InventoryWorkflows.Transfer.EnsureCanTransition(t.Status, TransferStatus.InTransit);
        var (userId, now) = (currentUser.RequireId(), clock.UtcNow());
        await db.ExecuteInTransactionAsync(async ct =>
        {
            await Claim(db.StockTransfers.Where(x => x.Id == id && x.Status == TransferStatus.Requested), ct,
                s => s.SetProperty(x => x.Status, TransferStatus.InTransit).SetProperty(x => x.DispatchedById, userId).SetProperty(x => x.DispatchedUtc, now));
            await ledger.PostAsync(t.Lines.Select(l => new Movement(l.ProductId, t.FromWarehouseId, l.FromLocationId, l.BatchNo, MovementType.TransferOut, -l.Quantity)),
                new MovementSource(nameof(StockTransfer), t.Id.ToString(), t.Number, $"to warehouse {t.ToWarehouseId}"), ct);
            db.Audit(userId, "transfer.dispatched", nameof(StockTransfer), t.Number, now);
            return 0;
        }, ct);
        return await GetTransferAsync(id, ct);
    }

    public async Task<TransferDto> ReceiveTransferAsync(Guid id, ReceiveTransferRequest r, CancellationToken ct)
    {
        var t = await LoadTransfer(id, ct);
        currentUser.EnsureWarehouse(t.ToWarehouseId);
        InventoryWorkflows.Transfer.EnsureCanTransition(t.Status, TransferStatus.Received);
        if (r.Lines.Select(l => l.LineId).Order().SequenceEqual(t.Lines.Select(l => l.Id).Order()) is false)
            throw new DomainException("Provide a received quantity for every line of the transfer.");
        var toLocations = r.Lines.Select(l => l.ToLocationId).Distinct().ToList();
        var valid = await db.WarehouseLocations.Where(l => toLocations.Contains(l.Id) && l.WarehouseId == t.ToWarehouseId && l.IsActive).CountAsync(ct);
        if (valid != toLocations.Count) throw new DomainException("Every receiving location must be an active location of the destination warehouse.");
        foreach (var rl in r.Lines)
            if (rl.QuantityReceived > t.Lines.First(l => l.Id == rl.LineId).Quantity)
                throw new DomainException("Received quantity cannot exceed the dispatched quantity.");

        var (userId, now) = (currentUser.RequireId(), clock.UtcNow());
        await db.ExecuteInTransactionAsync(async ct =>
        {
            await Claim(db.StockTransfers.Where(x => x.Id == id && x.Status == TransferStatus.InTransit), ct,
                s => s.SetProperty(x => x.Status, TransferStatus.Received).SetProperty(x => x.ReceivedById, userId).SetProperty(x => x.ReceivedUtc, now));
            var tracked = await db.StockTransfers.Include(x => x.Lines).FirstAsync(x => x.Id == id, ct);
            foreach (var rl in r.Lines)
            {
                var line = tracked.Lines.First(l => l.Id == rl.LineId);
                line.QuantityReceived = rl.QuantityReceived;
                line.ToLocationId = rl.ToLocationId;
            }
            await ledger.PostAsync(r.Lines.Where(l => l.QuantityReceived > 0).Select(rl =>
            {
                var line = t.Lines.First(l => l.Id == rl.LineId);
                return new Movement(line.ProductId, t.ToWarehouseId, rl.ToLocationId, line.BatchNo, MovementType.TransferIn, rl.QuantityReceived, ExpiryDate: line.ExpiryDate);
            }), new MovementSource(nameof(StockTransfer), t.Id.ToString(), t.Number, $"from warehouse {t.FromWarehouseId}"), ct);
            var shortage = t.Lines.Sum(l => l.Quantity) - r.Lines.Sum(l => l.QuantityReceived);
            db.Audit(userId, "transfer.received", nameof(StockTransfer), t.Number, now, shortage > 0 ? $"short by {shortage}" : null);
            return 0;
        }, ct);
        return await GetTransferAsync(id, ct);
    }

    public async Task<TransferDto> CancelTransferAsync(Guid id, CancellationToken ct)
    {
        var t = await LoadTransfer(id, ct);
        currentUser.EnsureWarehouse(t.FromWarehouseId);
        InventoryWorkflows.Transfer.EnsureCanTransition(t.Status, TransferStatus.Cancelled);
        await Claim(db.StockTransfers.Where(x => x.Id == id && x.Status == TransferStatus.Requested), ct, s => s.SetProperty(x => x.Status, TransferStatus.Cancelled));
        db.Audit(currentUser.UserId, "transfer.cancelled", nameof(StockTransfer), t.Number, clock.UtcNow());
        await db.SaveChangesAsync(ct);
        return await GetTransferAsync(id, ct);
    }

    public Task<PagedResult<TransferDto>> TransfersAsync(DocQuery q, CancellationToken ct)
    {
        var query = db.StockTransfers.AsNoTracking();
        if (currentUser.AllowedWarehouses() is { } ids) query = query.Where(t => ids.Contains(t.FromWarehouseId) || ids.Contains(t.ToWarehouseId));
        if (q.WarehouseId is not null) query = query.Where(t => t.FromWarehouseId == q.WarehouseId || t.ToWarehouseId == q.WarehouseId);
        if (Enum.TryParse<TransferStatus>(q.Status, true, out var st)) query = query.Where(t => t.Status == st);
        return query.OrderByDescending(t => t.CreatedUtc).Select(TransferProjection).ToPagedAsync(q.Page, q.PageSize, ct);
    }

    public async Task<TransferDto> GetTransferAsync(Guid id, CancellationToken ct)
    {
        var dto = await db.StockTransfers.AsNoTracking().Where(t => t.Id == id).Select(TransferProjection).FirstOrDefaultAsync(ct)
                  ?? throw new NotFoundException(nameof(StockTransfer), id);
        if (currentUser.AllowedWarehouses() is { } ids && !ids.Contains(dto.FromWarehouseId) && !ids.Contains(dto.ToWarehouseId))
            throw new NotFoundException(nameof(StockTransfer), id);
        return dto;
    }

    // ======================= Stock counts =======================

    public async Task<CountDto> CreateCountAsync(CreateCountRequest r, CancellationToken ct)
    {
        currentUser.EnsureWarehouse(r.WarehouseId);
        var zone = string.IsNullOrWhiteSpace(r.Zone) ? null : r.Zone.Trim().ToUpperInvariant();
        var userId = currentUser.RequireId();
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            // Snapshot every non-empty balance in scope; posting later books (counted − snapshot).
            var snapshot = await db.InventoryBalances.AsNoTracking()
                .Where(b => b.WarehouseId == r.WarehouseId && (zone == null || b.Location.Zone == zone) && b.OnHand != 0)
                .Select(b => new { b.ProductId, b.LocationId, b.BatchNo, b.OnHand }).ToListAsync(ct);
            if (snapshot.Count == 0) throw new DomainException("There is no stock to count in this warehouse/zone.");
            var c = new StockCount
            {
                Number = await DocumentNumbers.NextAsync(db, "CNT", Year, ct), WarehouseId = r.WarehouseId, Zone = zone,
                Status = StockCountStatus.Open, CreatedById = userId, CreatedUtc = clock.UtcNow(),
                Lines = snapshot.Select(s => new StockCountLine { ProductId = s.ProductId, LocationId = s.LocationId, BatchNo = s.BatchNo, SystemQuantity = s.OnHand }).ToList(),
            };
            db.StockCounts.Add(c);
            db.Audit(userId, "count.opened", nameof(StockCount), c.Number, clock.UtcNow(), $"{c.Lines.Count} lines");
            return c.Id;
        }, ct);
        return await GetCountAsync(id, ct);
    }

    public async Task<CountDto> UpdateCountAsync(Guid id, UpdateCountRequest r, CancellationToken ct)
    {
        var c = await db.StockCounts.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(nameof(StockCount), id);
        currentUser.EnsureWarehouse(c.WarehouseId);
        if (c.Status != StockCountStatus.Open) throw new DomainException("This count is closed.");
        foreach (var l in r.Lines)
        {
            var line = c.Lines.FirstOrDefault(x => x.Id == l.LineId) ?? throw new DomainException($"Line {l.LineId} is not part of this count.");
            line.CountedQuantity = l.CountedQuantity;
        }
        await db.SaveChangesAsync(ct);
        return await GetCountAsync(id, ct);
    }

    public async Task<CountDto> PostCountAsync(Guid id, CancellationToken ct)
    {
        var c = await db.StockCounts.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(nameof(StockCount), id);
        currentUser.EnsureWarehouse(c.WarehouseId);
        InventoryWorkflows.Count.EnsureCanTransition(c.Status, StockCountStatus.Posted);
        if (c.Lines.All(l => l.CountedQuantity is null)) throw new DomainException("Enter at least one counted quantity before posting.");
        var (userId, now) = (currentUser.RequireId(), clock.UtcNow());
        await db.ExecuteInTransactionAsync(async ct =>
        {
            await Claim(db.StockCounts.Where(x => x.Id == id && x.Status == StockCountStatus.Open), ct,
                s => s.SetProperty(x => x.Status, StockCountStatus.Posted).SetProperty(x => x.PostedById, userId).SetProperty(x => x.PostedUtc, now));
            // Variance vs the snapshot is applied to the CURRENT balance, so stock that moved during counting stays correct.
            await ledger.PostAsync(c.Lines.Where(l => l.CountedQuantity is { } q && q != l.SystemQuantity)
                .Select(l => new Movement(l.ProductId, c.WarehouseId, l.LocationId, l.BatchNo, MovementType.CountCorrection, l.CountedQuantity!.Value - l.SystemQuantity)),
                new MovementSource(nameof(StockCount), c.Id.ToString(), c.Number, "physical count"), ct);
            db.Audit(userId, "count.posted", nameof(StockCount), c.Number, now);
            return 0;
        }, ct);
        return await GetCountAsync(id, ct);
    }

    public async Task<CountDto> CancelCountAsync(Guid id, CancellationToken ct)
    {
        var c = await db.StockCounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(nameof(StockCount), id);
        currentUser.EnsureWarehouse(c.WarehouseId);
        InventoryWorkflows.Count.EnsureCanTransition(c.Status, StockCountStatus.Cancelled);
        await Claim(db.StockCounts.Where(x => x.Id == id && x.Status == StockCountStatus.Open), ct, s => s.SetProperty(x => x.Status, StockCountStatus.Cancelled));
        return await GetCountAsync(id, ct);
    }

    public Task<PagedResult<CountDto>> CountsAsync(DocQuery q, CancellationToken ct)
    {
        var query = db.StockCounts.AsNoTracking();
        if (currentUser.AllowedWarehouses() is { } ids) query = query.Where(c => ids.Contains(c.WarehouseId));
        if (q.WarehouseId is not null) query = query.Where(c => c.WarehouseId == q.WarehouseId);
        if (Enum.TryParse<StockCountStatus>(q.Status, true, out var st)) query = query.Where(c => c.Status == st);
        return query.OrderByDescending(c => c.CreatedUtc).Select(CountProjection(withLines: false)).ToPagedAsync(q.Page, q.PageSize, ct);
    }

    public async Task<CountDto> GetCountAsync(Guid id, CancellationToken ct)
    {
        var dto = await db.StockCounts.AsNoTracking().Where(c => c.Id == id).Select(CountProjection(withLines: true)).FirstOrDefaultAsync(ct)
                  ?? throw new NotFoundException(nameof(StockCount), id);
        currentUser.EnsureWarehouse(dto.WarehouseId);
        return dto;
    }

    // ======================= helpers =======================

    private static async Task Claim<T>(IQueryable<T> expected, CancellationToken ct,
        Action<Microsoft.EntityFrameworkCore.Query.UpdateSettersBuilder<T>> set) where T : class
    {
        if (await expected.ExecuteUpdateAsync(set, ct) == 0)
            throw new ConflictException("This document was changed by someone else just now. Reload it and try again.");
    }

    private async Task<Dictionary<long, InventoryBalance>> LoadBalances(IEnumerable<long> ids, int warehouseId, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        if (wanted.Count != ids.Count()) throw new DomainException("Each stock line can appear only once.");
        var found = await db.InventoryBalances.AsNoTracking().Where(b => wanted.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);
        if (found.Count != wanted.Count || found.Values.Any(b => b.WarehouseId != warehouseId))
            throw new DomainException("Every line must refer to stock in the selected warehouse.");
        return found;
    }

    private async Task<StockTransfer> LoadTransfer(Guid id, CancellationToken ct) =>
        await db.StockTransfers.AsNoTracking().Include(t => t.Lines).FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException(nameof(StockTransfer), id);

    private System.Linq.Expressions.Expression<Func<StockAdjustment, AdjustmentDto>> AdjustmentProjection(bool withLines) => a => new AdjustmentDto(
        a.Id, a.Number, a.WarehouseId, a.Warehouse.Code, a.Reason, a.Note, a.Status,
        db.Users.Where(u => u.Id == a.RequestedById).Select(u => u.FullName).First(), a.RequestedById, a.RequestedUtc,
        db.Users.Where(u => u.Id == a.DecidedById).Select(u => u.FullName).FirstOrDefault(), a.DecidedUtc, a.DecisionNote,
        withLines
            ? a.Lines.Select(l => new DocLineDto(l.Id, l.ProductId, l.Product.Sku, l.Product.Name, l.Product.Unit, l.LocationId, l.Location.Code,
                l.BatchNo, l.QuantityChange, null, null, null)).ToList()
            : new List<DocLineDto>());

    private System.Linq.Expressions.Expression<Func<StockTransfer, TransferDto>> TransferProjection => t => new TransferDto(
        t.Id, t.Number, t.FromWarehouseId, t.FromWarehouse.Code, t.ToWarehouseId, t.ToWarehouse.Code, t.Status, t.Note,
        db.Users.Where(u => u.Id == t.CreatedById).Select(u => u.FullName).First(), t.CreatedUtc, t.DispatchedUtc, t.ReceivedUtc,
        t.Lines.Select(l => new DocLineDto(l.Id, l.ProductId, l.Product.Sku, l.Product.Name, l.Product.Unit, l.FromLocationId, l.FromLocation.Code,
            l.BatchNo, l.Quantity, l.QuantityReceived, l.ToLocationId,
            db.WarehouseLocations.Where(x => x.Id == l.ToLocationId).Select(x => x.Code).FirstOrDefault())).ToList());

    private System.Linq.Expressions.Expression<Func<StockCount, CountDto>> CountProjection(bool withLines) => c => new CountDto(
        c.Id, c.Number, c.WarehouseId, c.Warehouse.Code, c.Zone, c.Status,
        db.Users.Where(u => u.Id == c.CreatedById).Select(u => u.FullName).First(), c.CreatedUtc, c.PostedUtc,
        c.Lines.Count, c.Lines.Count(l => l.CountedQuantity != null), c.Lines.Count(l => l.CountedQuantity != null && l.CountedQuantity != l.SystemQuantity),
        withLines
            ? c.Lines.OrderBy(l => l.Location.Code).ThenBy(l => l.Product.Sku).Select(l => new DocLineDto(l.Id, l.ProductId, l.Product.Sku, l.Product.Name,
                l.Product.Unit, l.LocationId, l.Location.Code, l.BatchNo, l.SystemQuantity, l.CountedQuantity, null, null)).ToList()
            : null);
}
