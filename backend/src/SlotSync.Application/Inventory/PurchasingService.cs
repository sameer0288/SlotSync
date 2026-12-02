using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SlotSync.Application.Common;
using SlotSync.Domain.Access;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Inventory;

namespace SlotSync.Application.Inventory;

public class PurchasingOptions
{
    // A PO above this total (₹, incl. GST) must be approved by someone other than its creator.
    public decimal SelfApprovalLimit { get; set; } = 50_000m;
    // How much more than ordered may be accepted (0 = never over-receive).
    public decimal OverReceiptTolerancePercent { get; set; }
}

// ---------------- DTOs ----------------
public record SupplierDto(int Id, string Code, string Name, string? ContactName, string? Email, string? Phone, string? TaxId,
    string Address, string? City, int PaymentTermsDays, bool IsActive, int OpenOrders);

public record SaveSupplierRequest(
    [Required, RegularExpression("^[A-Z0-9-]{2,20}$", ErrorMessage = "Code: 2-20 uppercase letters, digits or dashes.")] string Code,
    [Required, StringLength(160, MinimumLength = 2)] string Name,
    [StringLength(100)] string? ContactName,
    [EmailAddress, StringLength(256)] string? Email,
    [StringLength(20)] string? Phone,
    [RegularExpression("^[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][1-9A-Z]Z[0-9A-Z]$", ErrorMessage = "GSTIN must be 15 characters, e.g. 29ABCDE1234F1Z5.")] string? TaxId,
    [Required, StringLength(300)] string Address,
    [StringLength(80)] string? City,
    [Range(0, 365)] int PaymentTermsDays,
    bool IsActive = true);

public record PoLineRequest([Range(1, int.MaxValue)] int ProductId, [Range(typeof(decimal), "0.001", "100000000")] decimal Quantity,
    [Range(typeof(decimal), "0", "100000000")] decimal UnitPrice, [Range(typeof(decimal), "0", "100")] decimal TaxRatePercent);

public record SavePurchaseOrderRequest(
    [Range(1, int.MaxValue)] int SupplierId, [Range(1, int.MaxValue)] int WarehouseId, DateOnly ExpectedDate,
    [StringLength(1000)] string? Notes, [Required, MinLength(1), MaxLength(200)] List<PoLineRequest> Lines, Guid? Version = null);

public record ReasonRequest([StringLength(500)] string? Reason, Guid? Version = null);

public record PoLineDto(int Id, int ProductId, string Sku, string ProductName, UnitOfMeasure Unit, bool TracksExpiry,
    decimal QuantityOrdered, decimal QuantityReceived, decimal QuantityRemaining, decimal UnitPrice, decimal TaxRatePercent,
    decimal LineSubtotal, decimal LineTax, decimal LineTotal);

public record PurchaseOrderDto(Guid Id, string Number, int SupplierId, string SupplierName, int WarehouseId, string WarehouseCode,
    PurchaseOrderStatus Status, DateOnly ExpectedDate, string? Notes, decimal Subtotal, decimal TaxTotal, decimal Total,
    string CreatedBy, Guid CreatedById, DateTime CreatedUtc, DateTime? SubmittedUtc, string? ApprovedBy, DateTime? ApprovedUtc,
    string? StatusReason, Guid Version, int LineCount, List<PoLineDto>? Lines);

public record PoQuery(string? Status = null, int? SupplierId = null, int? WarehouseId = null, string? Search = null, int Page = 1, int PageSize = 20);

public record GrnLineRequest(int PurchaseOrderLineId, [Range(1, int.MaxValue)] int LocationId,
    [Range(typeof(decimal), "0", "100000000")] decimal QuantityShipped,
    [Range(typeof(decimal), "0", "100000000")] decimal QuantityAccepted,
    [Range(typeof(decimal), "0", "100000000")] decimal QuantityDamaged,
    [StringLength(40)] string? BatchNo, DateOnly? ExpiryDate);

public record CreateGoodsReceiptRequest(Guid PurchaseOrderId, [StringLength(60)] string? SupplierDeliveryNote, [StringLength(500)] string? Notes,
    [Required, MinLength(1)] List<GrnLineRequest> Lines);

public record GrnLineDto(int Id, int PurchaseOrderLineId, string Sku, string ProductName, string LocationCode, string BatchNo, DateOnly? ExpiryDate,
    decimal QuantityShipped, decimal QuantityAccepted, decimal QuantityDamaged, decimal QuantityMissing);

public record GoodsReceiptDto(Guid Id, string Number, Guid PurchaseOrderId, string PurchaseOrderNumber, string SupplierName, int WarehouseId,
    string WarehouseCode, string? SupplierDeliveryNote, string? Notes, string ReceivedBy, DateTime ReceivedUtc,
    decimal TotalAccepted, decimal TotalDamaged, decimal TotalMissing, List<GrnLineDto>? Lines);

public class PurchasingService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock, StockLedger ledger, IOptions<PurchasingOptions> options)
{
    // ======================= Suppliers =======================

    public Task<List<SupplierDto>> SuppliersAsync(bool includeInactive, string? search, CancellationToken ct)
    {
        var q = db.Suppliers.AsNoTracking();
        if (!includeInactive) q = q.Where(s => s.IsActive);
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(s => s.Name.Contains(search) || s.Code.Contains(search) || s.TaxId == search);
        return q.OrderBy(s => s.Name).Select(s => new SupplierDto(s.Id, s.Code, s.Name, s.ContactName, s.Email, s.Phone, s.TaxId, s.Address,
                s.City, s.PaymentTermsDays, s.IsActive,
                db.PurchaseOrders.Count(p => p.SupplierId == s.Id && (p.Status == PurchaseOrderStatus.Approved || p.Status == PurchaseOrderStatus.PartiallyReceived))))
            .ToListAsync(ct);
    }

    public async Task<SupplierDto> SaveSupplierAsync(int? id, SaveSupplierRequest r, CancellationToken ct)
    {
        if (await db.Suppliers.AnyAsync(s => s.Code == r.Code && s.Id != id, ct)) throw new ConflictException($"Supplier code {r.Code} is already used.");
        var s = id is null ? db.Suppliers.Add(new Supplier { CreatedAtUtc = clock.UtcNow() }).Entity
            : await db.Suppliers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(nameof(Supplier), id);
        (s.Code, s.Name, s.ContactName, s.Email, s.Phone, s.TaxId, s.Address, s.City, s.PaymentTermsDays, s.IsActive) =
            (r.Code, r.Name.Trim(), r.ContactName?.Trim(), r.Email?.Trim().ToLowerInvariant(), r.Phone?.Trim(), r.TaxId, r.Address.Trim(), r.City?.Trim(), r.PaymentTermsDays, r.IsActive);
        await db.SaveChangesAsync(ct);
        db.Audit(currentUser.UserId, id is null ? "supplier.created" : "supplier.updated", nameof(Supplier), s.Id, clock.UtcNow(), s.Code);
        await db.SaveChangesAsync(ct);
        return (await SuppliersAsync(true, null, ct)).First(x => x.Id == s.Id);
    }

    // ======================= Purchase orders =======================

    public async Task<PurchaseOrderDto> CreateAsync(SavePurchaseOrderRequest r, CancellationToken ct)
    {
        await ValidatePo(r, ct);
        var userId = currentUser.RequireId();
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            var po = new PurchaseOrder
            {
                Number = await DocumentNumbers.NextAsync(db, "PO", clock.UtcNow().Year, ct), Status = PurchaseOrderStatus.Draft,
                CreatedById = userId, CreatedUtc = clock.UtcNow(),
            };
            Apply(po, r);
            db.PurchaseOrders.Add(po);
            db.Audit(userId, "po.created", nameof(PurchaseOrder), po.Number, clock.UtcNow(), $"total {po.Total}");
            return po.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    // Only drafts (or rejected orders being reworked) can be edited.
    public async Task<PurchaseOrderDto> UpdateAsync(Guid id, SavePurchaseOrderRequest r, CancellationToken ct)
    {
        var po = await LoadTracked(id, r.Version, ct);
        if (po.Status is not (PurchaseOrderStatus.Draft or PurchaseOrderStatus.Rejected)) throw new DomainException("Only draft or rejected orders can be edited.");
        await ValidatePo(r, ct);
        if (po.Status == PurchaseOrderStatus.Rejected) po.Status = PurchaseOrderStatus.Draft;
        db.PurchaseOrderLines.RemoveRange(po.Lines);
        po.Lines = [];
        Apply(po, r);
        return await Save(po, "po.updated", null, ct);
    }

    public async Task<PurchaseOrderDto> SubmitAsync(Guid id, ReasonRequest r, CancellationToken ct)
    {
        var po = await LoadTracked(id, r.Version, ct);
        Transition(po, PurchaseOrderStatus.PendingApproval);
        po.SubmittedUtc = clock.UtcNow();
        po.StatusReason = null;
        return await Save(po, "po.submitted", null, ct);
    }

    public async Task<PurchaseOrderDto> ApproveAsync(Guid id, ReasonRequest r, CancellationToken ct)
    {
        var po = await LoadTracked(id, r.Version, ct);
        // Segregation of duties for larger orders: the buyer can't approve their own big spend.
        if (po.CreatedById == currentUser.UserId && po.Total > options.Value.SelfApprovalLimit)
            throw new ForbiddenException($"Orders above ₹{options.Value.SelfApprovalLimit:N0} must be approved by someone other than their creator.");
        Transition(po, PurchaseOrderStatus.Approved);
        po.ApprovedById = currentUser.RequireId();
        po.ApprovedUtc = clock.UtcNow();
        return await Save(po, "po.approved", r.Reason, ct);
    }

    public async Task<PurchaseOrderDto> RejectAsync(Guid id, ReasonRequest r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Reason)) throw new DomainException("Give a reason so the buyer can fix the order.");
        var po = await LoadTracked(id, r.Version, ct);
        Transition(po, PurchaseOrderStatus.Rejected);
        po.StatusReason = r.Reason.Trim();
        return await Save(po, "po.rejected", r.Reason, ct);
    }

    public async Task<PurchaseOrderDto> CancelAsync(Guid id, ReasonRequest r, CancellationToken ct)
    {
        var po = await LoadTracked(id, r.Version, ct);
        if (po.Lines.Any(l => l.QuantityReceived > 0)) throw new DomainException("Goods were already received; close the order instead of cancelling it.");
        Transition(po, PurchaseOrderStatus.Cancelled);
        po.StatusReason = r.Reason?.Trim();
        return await Save(po, "po.cancelled", r.Reason, ct);
    }

    // Short-close: accept that the rest will never arrive.
    public async Task<PurchaseOrderDto> CloseAsync(Guid id, ReasonRequest r, CancellationToken ct)
    {
        var po = await LoadTracked(id, r.Version, ct);
        Transition(po, PurchaseOrderStatus.Closed);
        po.StatusReason = r.Reason?.Trim() ?? "Closed short";
        return await Save(po, "po.closed", r.Reason, ct);
    }

    public Task<PagedResult<PurchaseOrderDto>> ListAsync(PoQuery q, CancellationToken ct)
    {
        var query = db.PurchaseOrders.AsNoTracking();
        if (currentUser.AllowedWarehouses() is { } ids) query = query.Where(p => ids.Contains(p.WarehouseId));
        if (Enum.TryParse<PurchaseOrderStatus>(q.Status, true, out var st)) query = query.Where(p => p.Status == st);
        else if (q.Status == "open") query = query.Where(p => p.Status == PurchaseOrderStatus.Approved || p.Status == PurchaseOrderStatus.PartiallyReceived);
        if (q.SupplierId is not null) query = query.Where(p => p.SupplierId == q.SupplierId);
        if (q.WarehouseId is not null) query = query.Where(p => p.WarehouseId == q.WarehouseId);
        if (!string.IsNullOrWhiteSpace(q.Search)) query = query.Where(p => p.Number.Contains(q.Search) || p.Supplier.Name.Contains(q.Search));
        return query.OrderByDescending(p => p.CreatedUtc).Select(Projection(false)).ToPagedAsync(q.Page, q.PageSize, ct);
    }

    public async Task<PurchaseOrderDto> GetAsync(Guid id, CancellationToken ct)
    {
        var dto = await db.PurchaseOrders.AsNoTracking().Where(p => p.Id == id).Select(Projection(true)).FirstOrDefaultAsync(ct)
                  ?? throw new NotFoundException(nameof(PurchaseOrder), id);
        currentUser.EnsureWarehouse(dto.WarehouseId);
        return dto;
    }

    // ======================= Goods receipt =======================

    /// <summary>
    /// Receive against an approved PO. One transaction: GRN number, PO lines + status (with the PO's concurrency
    /// token, so two GRNs for the same PO can't both over-receive), stock receipts via the ledger, inbound shipment
    /// marked arrived. Idempotency-Key makes a retried submit return the first GRN.
    /// </summary>
    public async Task<GoodsReceiptDto> ReceiveAsync(CreateGoodsReceiptRequest r, string? idempotencyKey, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(idempotencyKey) &&
            await db.GoodsReceipts.Where(g => g.IdempotencyKey == idempotencyKey).Select(g => (Guid?)g.Id).FirstOrDefaultAsync(ct) is { } existing)
            return await GetReceiptAsync(existing, ct);

        var userId = currentUser.RequireId();
        try
        {
            var grnId = await db.ExecuteInTransactionAsync(async ct =>
            {
                var po = await db.PurchaseOrders.Include(p => p.Lines).ThenInclude(l => l.Product).FirstOrDefaultAsync(p => p.Id == r.PurchaseOrderId, ct)
                         ?? throw new NotFoundException(nameof(PurchaseOrder), r.PurchaseOrderId);
                currentUser.EnsureWarehouse(po.WarehouseId);
                if (po.Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.PartiallyReceived))
                    throw new DomainException($"Goods can only be received against an approved order (this one is {po.Status}).");

                var locations = await db.WarehouseLocations.AsNoTracking().Where(l => l.WarehouseId == po.WarehouseId && l.IsActive).ToListAsync(ct);
                var quarantine = locations.FirstOrDefault(l => l.Type == LocationType.Quarantine);
                var now = clock.UtcNow();
                var grn = new GoodsReceipt
                {
                    Number = await DocumentNumbers.NextAsync(db, "GRN", now.Year, ct), PurchaseOrderId = po.Id, WarehouseId = po.WarehouseId,
                    SupplierDeliveryNote = r.SupplierDeliveryNote?.Trim(), Notes = r.Notes?.Trim(), ReceivedById = userId, ReceivedUtc = now,
                    IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey,
                };
                var moves = new List<Movement>();
                var tolerance = 1 + options.Value.OverReceiptTolerancePercent / 100m;

                foreach (var lr in r.Lines.Where(l => l.QuantityShipped > 0 || l.QuantityAccepted > 0 || l.QuantityDamaged > 0))
                {
                    var line = po.Lines.FirstOrDefault(l => l.Id == lr.PurchaseOrderLineId) ?? throw new DomainException($"Line {lr.PurchaseOrderLineId} is not on {po.Number}.");
                    var loc = locations.FirstOrDefault(l => l.Id == lr.LocationId) ?? throw new DomainException("Receiving location must be an active location of the order's warehouse.");
                    if (loc.Type == LocationType.Quarantine) throw new DomainException("Put good units into a receiving or storage location; damaged units go to quarantine automatically.");
                    if (lr.QuantityAccepted + lr.QuantityDamaged > lr.QuantityShipped)
                        throw new DomainException($"{line.Product.Sku}: accepted + damaged cannot exceed the shipped quantity.");
                    if (line.QuantityReceived + lr.QuantityAccepted > line.QuantityOrdered * tolerance)
                        throw new DomainException($"{line.Product.Sku}: receiving {lr.QuantityAccepted} would exceed the ordered {line.QuantityOrdered} (already received {line.QuantityReceived}).");
                    var batch = lr.BatchNo?.Trim().ToUpperInvariant() ?? "";
                    if (line.Product.TracksExpiry && (lr.QuantityAccepted > 0 || lr.QuantityDamaged > 0) && (batch == "" || lr.ExpiryDate is null))
                        throw new DomainException($"{line.Product.Sku} tracks expiry: batch and expiry date are required.");

                    line.QuantityReceived += lr.QuantityAccepted;
                    grn.Lines.Add(new GoodsReceiptLine
                    {
                        PurchaseOrderLineId = line.Id, ProductId = line.ProductId, LocationId = loc.Id, BatchNo = batch, ExpiryDate = lr.ExpiryDate,
                        QuantityShipped = lr.QuantityShipped, QuantityAccepted = lr.QuantityAccepted, QuantityDamaged = lr.QuantityDamaged,
                        QuantityMissing = lr.QuantityShipped - lr.QuantityAccepted - lr.QuantityDamaged,
                    });
                    if (lr.QuantityAccepted > 0)
                        moves.Add(new Movement(line.ProductId, po.WarehouseId, loc.Id, batch, MovementType.Receipt, lr.QuantityAccepted, ExpiryDate: lr.ExpiryDate, UnitCost: line.UnitPrice));
                    if (lr.QuantityDamaged > 0) // physically here, never sellable; kept apart for the supplier return
                        moves.Add(new Movement(line.ProductId, po.WarehouseId, (quarantine ?? loc).Id, batch, MovementType.Receipt, 0, Damaged: lr.QuantityDamaged, ExpiryDate: lr.ExpiryDate, UnitCost: line.UnitPrice));
                }
                if (grn.Lines.Count == 0) throw new DomainException("Enter at least one received quantity.");

                var next = po.Lines.All(l => l.QuantityReceived >= l.QuantityOrdered) ? PurchaseOrderStatus.Received : PurchaseOrderStatus.PartiallyReceived;
                PurchasingWorkflows.PurchaseOrder.EnsureCanTransition(po.Status, next);
                po.Status = next;
                po.Version = Guid.NewGuid(); // a concurrent GRN on this PO now fails its save instead of double-counting
                db.GoodsReceipts.Add(grn);

                // The supplier's shipment(s) for this PO have arrived.
                foreach (var s in await db.Shipments.Where(s => s.PurchaseOrderId == po.Id && (s.Status == ShipmentStatus.InTransit || s.Status == ShipmentStatus.Exception)).ToListAsync(ct))
                {
                    s.History.Add(new ShipmentStatusHistory { FromStatus = s.Status, ToStatus = ShipmentStatus.Delivered, Note = $"Received on {grn.Number}", ChangedById = userId, ChangedUtc = now });
                    (s.Status, s.DeliveredUtc, s.Version) = (ShipmentStatus.Delivered, now, Guid.NewGuid());
                }

                await ledger.PostAsync(moves, new MovementSource(nameof(GoodsReceipt), grn.Id.ToString(), grn.Number, $"{po.Number}"), ct);
                db.Audit(userId, "grn.posted", nameof(GoodsReceipt), grn.Number, now, $"{po.Number} → {po.Status}");
                return grn.Id;
            }, ct);
            return await GetReceiptAsync(grnId, ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Another receipt for this order was posted at the same moment. Reload the order and try again.");
        }
        catch (DbUpdateException) when (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            // Same key submitted twice in parallel: the unique index let one through; return that one. Anything else rethrows.
            db.ChangeTracker.Clear();
            var winner = await db.GoodsReceipts.Where(g => g.IdempotencyKey == idempotencyKey).Select(g => (Guid?)g.Id).FirstOrDefaultAsync(ct);
            if (winner is null) throw;
            return await GetReceiptAsync(winner.Value, ct);
        }
    }

    public Task<PagedResult<GoodsReceiptDto>> ReceiptsAsync(Guid? purchaseOrderId, int page, int pageSize, CancellationToken ct)
    {
        var q = db.GoodsReceipts.AsNoTracking();
        if (currentUser.AllowedWarehouses() is { } ids) q = q.Where(g => ids.Contains(g.WarehouseId));
        if (purchaseOrderId is not null) q = q.Where(g => g.PurchaseOrderId == purchaseOrderId);
        return q.OrderByDescending(g => g.ReceivedUtc).Select(ReceiptProjection(false)).ToPagedAsync(page, pageSize, ct);
    }

    public async Task<GoodsReceiptDto> GetReceiptAsync(Guid id, CancellationToken ct)
    {
        var dto = await db.GoodsReceipts.AsNoTracking().Where(g => g.Id == id).Select(ReceiptProjection(true)).FirstOrDefaultAsync(ct)
                  ?? throw new NotFoundException(nameof(GoodsReceipt), id);
        currentUser.EnsureWarehouse(dto.WarehouseId);
        return dto;
    }

    // ======================= helpers =======================

    private async Task ValidatePo(SavePurchaseOrderRequest r, CancellationToken ct)
    {
        currentUser.EnsureWarehouse(r.WarehouseId);
        if (!await db.Suppliers.AnyAsync(s => s.Id == r.SupplierId && s.IsActive, ct)) throw new DomainException("Unknown or inactive supplier.");
        if (!await db.Warehouses.AnyAsync(w => w.Id == r.WarehouseId && w.IsActive, ct)) throw new DomainException("Unknown or inactive warehouse.");
        if (r.ExpectedDate < DateOnly.FromDateTime(clock.UtcNow())) throw new DomainException("Expected date cannot be in the past.");
        var ids = r.Lines.Select(l => l.ProductId).ToList();
        if (ids.Distinct().Count() != ids.Count) throw new DomainException("Each product can appear only once; combine the quantities.");
        if (await db.Products.CountAsync(p => ids.Contains(p.Id) && p.IsActive, ct) != ids.Count) throw new DomainException("One or more products are unknown or discontinued.");
    }

    private static void Apply(PurchaseOrder po, SavePurchaseOrderRequest r)
    {
        (po.SupplierId, po.WarehouseId, po.ExpectedDate, po.Notes) = (r.SupplierId, r.WarehouseId, r.ExpectedDate, r.Notes?.Trim());
        po.Lines.AddRange(r.Lines.Select(l => new PurchaseOrderLine
            { ProductId = l.ProductId, QuantityOrdered = l.Quantity, UnitPrice = decimal.Round(l.UnitPrice, 2), TaxRatePercent = l.TaxRatePercent }));
        po.RecalculateTotals(); // never trust totals sent by the client
    }

    private async Task<PurchaseOrder> LoadTracked(Guid id, Guid? version, CancellationToken ct)
    {
        var po = await db.PurchaseOrders.Include(p => p.Lines).FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException(nameof(PurchaseOrder), id);
        currentUser.EnsureWarehouse(po.WarehouseId);
        if (version is not null && version != po.Version) throw new ConflictException("This order was changed by someone else. Reload it and try again.");
        return po;
    }

    private static void Transition(PurchaseOrder po, PurchaseOrderStatus to)
    {
        PurchasingWorkflows.PurchaseOrder.EnsureCanTransition(po.Status, to);
        po.Status = to;
    }

    private async Task<PurchaseOrderDto> Save(PurchaseOrder po, string action, string? details, CancellationToken ct)
    {
        po.Version = Guid.NewGuid();
        db.Audit(currentUser.UserId, action, nameof(PurchaseOrder), po.Number, clock.UtcNow(), details);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("This order was changed by someone else. Reload it and try again."); }
        return await GetAsync(po.Id, ct);
    }

    private System.Linq.Expressions.Expression<Func<PurchaseOrder, PurchaseOrderDto>> Projection(bool withLines) => p => new PurchaseOrderDto(
        p.Id, p.Number, p.SupplierId, p.Supplier.Name, p.WarehouseId, p.Warehouse.Code, p.Status, p.ExpectedDate, p.Notes,
        p.Subtotal, p.TaxTotal, p.Total,
        db.Users.Where(u => u.Id == p.CreatedById).Select(u => u.FullName).First(), p.CreatedById, p.CreatedUtc, p.SubmittedUtc,
        db.Users.Where(u => u.Id == p.ApprovedById).Select(u => u.FullName).FirstOrDefault(), p.ApprovedUtc, p.StatusReason, p.Version,
        p.Lines.Count,
        withLines
            ? p.Lines.OrderBy(l => l.Id).Select(l => new PoLineDto(l.Id, l.ProductId, l.Product.Sku, l.Product.Name, l.Product.Unit, l.Product.TracksExpiry,
                l.QuantityOrdered, l.QuantityReceived, l.QuantityOrdered - l.QuantityReceived > 0 ? l.QuantityOrdered - l.QuantityReceived : 0,
                l.UnitPrice, l.TaxRatePercent, l.LineSubtotal, l.LineTax, l.LineTotal)).ToList()
            : null);

    private System.Linq.Expressions.Expression<Func<GoodsReceipt, GoodsReceiptDto>> ReceiptProjection(bool withLines) => g => new GoodsReceiptDto(
        g.Id, g.Number, g.PurchaseOrderId, g.PurchaseOrder.Number, g.PurchaseOrder.Supplier.Name, g.WarehouseId,
        db.Warehouses.Where(w => w.Id == g.WarehouseId).Select(w => w.Code).First(), g.SupplierDeliveryNote, g.Notes,
        db.Users.Where(u => u.Id == g.ReceivedById).Select(u => u.FullName).First(), g.ReceivedUtc,
        g.Lines.Sum(l => l.QuantityAccepted), g.Lines.Sum(l => l.QuantityDamaged), g.Lines.Sum(l => l.QuantityMissing),
        withLines
            ? g.Lines.Select(l => new GrnLineDto(l.Id, l.PurchaseOrderLineId, l.Product.Sku, l.Product.Name, l.Location.Code, l.BatchNo, l.ExpiryDate,
                l.QuantityShipped, l.QuantityAccepted, l.QuantityDamaged, l.QuantityMissing)).ToList()
            : null);
}
