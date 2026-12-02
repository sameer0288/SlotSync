using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Inventory;
using SlotSync.Domain.Rules;

namespace SlotSync.Application.Inventory;

public record CreateInboundShipmentRequest(
    [StringLength(80)] string? Carrier, [StringLength(80)] string? TrackingRef, DateTime ExpectedUtc, [StringLength(500)] string? Notes);

public record ShipmentStatusRequest(ShipmentStatus Status, [StringLength(300)] string? Note, Guid? Version = null);

public record ShipmentHistoryDto(ShipmentStatus? FromStatus, ShipmentStatus ToStatus, string? Note, string? ChangedBy, DateTime ChangedUtc);

public record ShipmentDto(Guid Id, string Number, ShipmentDirection Direction, Guid? PurchaseOrderId, string? OrderNumber, string? Counterparty,
    int WarehouseId, string WarehouseCode, ShipmentStatus Status, string? Carrier, string? TrackingRef, DateTime ExpectedUtc,
    DateTime? DispatchedUtc, DateTime? DeliveredUtc, bool IsLate, string? Notes, DateTime CreatedUtc, Guid Version,
    List<ShipmentStatus> NextStatuses, List<ShipmentHistoryDto>? History);

public record ShipmentQuery(ShipmentDirection? Direction = null, string? Status = null, int? WarehouseId = null, int Page = 1, int PageSize = 20);

/// <summary>Shipments of both directions. Every status change is validated by the direction's state machine and logged.</summary>
public class ShipmentService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    public static StateMachine<ShipmentStatus> MachineFor(ShipmentDirection d) =>
        d == ShipmentDirection.Inbound ? PurchasingWorkflows.InboundShipment : throw new DomainException("Outbound shipments arrive with sales orders.");

    // The supplier has shipped (or announced) goods for an approved PO.
    public async Task<ShipmentDto> CreateInboundAsync(Guid purchaseOrderId, CreateInboundShipmentRequest r, CancellationToken ct)
    {
        var po = await db.PurchaseOrders.AsNoTracking().FirstOrDefaultAsync(p => p.Id == purchaseOrderId, ct) ?? throw new NotFoundException(nameof(PurchaseOrder), purchaseOrderId);
        currentUser.EnsureWarehouse(po.WarehouseId);
        if (po.Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.PartiallyReceived))
            throw new DomainException("Shipments can only be recorded for approved orders that are still open.");
        var (userId, now) = (currentUser.RequireId(), clock.UtcNow());
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            var s = new Shipment
            {
                Number = await DocumentNumbers.NextAsync(db, "SHP", now.Year, ct), Direction = ShipmentDirection.Inbound, PurchaseOrderId = po.Id,
                WarehouseId = po.WarehouseId, Status = ShipmentStatus.InTransit, Carrier = r.Carrier?.Trim(), TrackingRef = r.TrackingRef?.Trim(),
                ExpectedUtc = Clock.AsUtc(r.ExpectedUtc), DispatchedUtc = now, Notes = r.Notes?.Trim(), CreatedById = userId, CreatedUtc = now,
            };
            s.History.Add(new ShipmentStatusHistory { ToStatus = ShipmentStatus.Created, ChangedById = userId, ChangedUtc = now, Note = "Supplier advised shipment" });
            s.History.Add(new ShipmentStatusHistory { FromStatus = ShipmentStatus.Created, ToStatus = ShipmentStatus.InTransit, ChangedById = userId, ChangedUtc = now });
            db.Shipments.Add(s);
            db.Audit(userId, "shipment.created", nameof(Shipment), s.Number, now, po.Number);
            return s.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<ShipmentDto> UpdateStatusAsync(Guid id, ShipmentStatusRequest r, CancellationToken ct)
    {
        var s = await db.Shipments.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(nameof(Shipment), id);
        currentUser.EnsureWarehouse(s.WarehouseId);
        if (r.Version is not null && r.Version != s.Version) throw new ConflictException("This shipment was updated by someone else. Reload it.");
        MachineFor(s.Direction).EnsureCanTransition(s.Status, r.Status);
        if (r.Status == ShipmentStatus.Exception && string.IsNullOrWhiteSpace(r.Note)) throw new DomainException("Describe the exception (delay, damage, wrong address...).");

        var (userId, now) = (currentUser.RequireId(), clock.UtcNow());
        db.ShipmentStatusHistory.Add(new ShipmentStatusHistory { ShipmentId = s.Id, FromStatus = s.Status, ToStatus = r.Status, Note = r.Note?.Trim(), ChangedById = userId, ChangedUtc = now });
        s.Status = r.Status;
        if (r.Status == ShipmentStatus.Delivered) s.DeliveredUtc = now;
        s.Version = Guid.NewGuid();
        db.Audit(userId, "shipment.status", nameof(Shipment), s.Number, now, r.Status.ToString());
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("This shipment was updated by someone else. Reload it."); }
        return await GetAsync(id, ct);
    }

    public Task<PagedResult<ShipmentDto>> ListAsync(ShipmentQuery q, CancellationToken ct)
    {
        var query = db.Shipments.AsNoTracking();
        if (currentUser.AllowedWarehouses() is { } ids) query = query.Where(s => ids.Contains(s.WarehouseId));
        if (q.Direction is not null) query = query.Where(s => s.Direction == q.Direction);
        if (q.WarehouseId is not null) query = query.Where(s => s.WarehouseId == q.WarehouseId);
        if (Enum.TryParse<ShipmentStatus>(q.Status, true, out var st)) query = query.Where(s => s.Status == st);
        else if (q.Status == "open") query = query.Where(s => s.Status != ShipmentStatus.Delivered && s.Status != ShipmentStatus.Cancelled);
        return query.OrderBy(s => s.Status == ShipmentStatus.Delivered || s.Status == ShipmentStatus.Cancelled).ThenBy(s => s.ExpectedUtc)
            .Select(Projection(false)).ToPagedAsync(q.Page, q.PageSize, ct);
    }

    public async Task<ShipmentDto> GetAsync(Guid id, CancellationToken ct)
    {
        var dto = await db.Shipments.AsNoTracking().Where(s => s.Id == id).Select(Projection(true)).FirstOrDefaultAsync(ct)
                  ?? throw new NotFoundException(nameof(Shipment), id);
        currentUser.EnsureWarehouse(dto.WarehouseId);
        return dto with { NextStatuses = MachineFor(dto.Direction).NextStates(dto.Status).ToList() };
    }

    private System.Linq.Expressions.Expression<Func<Shipment, ShipmentDto>> Projection(bool withHistory)
    {
        var now = clock.UtcNow();
        return s => new ShipmentDto(s.Id, s.Number, s.Direction, s.PurchaseOrderId,
            s.PurchaseOrder != null ? s.PurchaseOrder.Number : null, s.PurchaseOrder != null ? s.PurchaseOrder.Supplier.Name : null,
            s.WarehouseId, s.Warehouse.Code, s.Status, s.Carrier, s.TrackingRef, s.ExpectedUtc, s.DispatchedUtc, s.DeliveredUtc,
            s.Status != ShipmentStatus.Delivered && s.Status != ShipmentStatus.Cancelled && s.ExpectedUtc < now,
            s.Notes, s.CreatedUtc, s.Version, new List<ShipmentStatus>(),
            withHistory
                ? s.History.OrderBy(h => h.ChangedUtc).ThenBy(h => h.Id).Select(h => new ShipmentHistoryDto(h.FromStatus, h.ToStatus, h.Note,
                    db.Users.Where(u => u.Id == h.ChangedById).Select(u => u.FullName).FirstOrDefault(), h.ChangedUtc)).ToList()
                : null);
    }
}
