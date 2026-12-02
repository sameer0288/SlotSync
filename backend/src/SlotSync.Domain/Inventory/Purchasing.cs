using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Rules;

namespace SlotSync.Domain.Inventory;

public class Supplier
{
    public int Id { get; set; }
    public string Code { get; set; } = "";           // "SUP-0007"
    public string Name { get; set; } = "";
    public string? ContactName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? TaxId { get; set; }               // GSTIN, 15 chars
    public string Address { get; set; } = "";
    public string? City { get; set; }
    public int PaymentTermsDays { get; set; } = 30;  // invoice due date = invoice date + terms
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}

public enum PurchaseOrderStatus
{
    Draft = 0, PendingApproval = 1, Approved = 2, PartiallyReceived = 3, Received = 4, Closed = 5, Cancelled = 6, Rejected = 7,
}

public class PurchaseOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Number { get; set; } = "";
    public int SupplierId { get; set; }
    public Supplier Supplier { get; set; } = null!;
    public int WarehouseId { get; set; }             // where the goods will be received
    public Warehouse Warehouse { get; set; } = null!;
    public PurchaseOrderStatus Status { get; set; }
    public DateOnly ExpectedDate { get; set; }
    public string? Notes { get; set; }
    public decimal Subtotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal Total { get; set; }
    public Guid CreatedById { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? SubmittedUtc { get; set; }
    public Guid? ApprovedById { get; set; }
    public DateTime? ApprovedUtc { get; set; }
    public string? StatusReason { get; set; }        // rejection / cancellation / short-close reason
    public Guid Version { get; set; } = Guid.NewGuid(); // concurrency token: two people acting on one PO -> second gets 409
    public List<PurchaseOrderLine> Lines { get; set; } = [];

    /// <summary>Recalculates every line and the header from quantities, prices and GST.</summary>
    public void RecalculateTotals()
    {
        foreach (var l in Lines)
            (l.LineSubtotal, l.LineTax, l.LineTotal) = PurchaseMath.Line(l.QuantityOrdered, l.UnitPrice, l.TaxRatePercent);
        Subtotal = Lines.Sum(l => l.LineSubtotal);
        TaxTotal = Lines.Sum(l => l.LineTax);
        Total = Subtotal + TaxTotal;
    }
}

public class PurchaseOrderLine
{
    public int Id { get; set; }
    public Guid PurchaseOrderId { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public decimal QuantityOrdered { get; set; }
    public decimal QuantityReceived { get; set; }    // good units received so far, across all GRNs
    public decimal UnitPrice { get; set; }
    public decimal TaxRatePercent { get; set; }
    public decimal LineSubtotal { get; set; }
    public decimal LineTax { get; set; }
    public decimal LineTotal { get; set; }
}

/// <summary>Goods Receipt Note: what physically arrived for a purchase order, posted to stock in one transaction.</summary>
public class GoodsReceipt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Number { get; set; } = "";
    public Guid PurchaseOrderId { get; set; }
    public PurchaseOrder PurchaseOrder { get; set; } = null!;
    public int WarehouseId { get; set; }
    public string? SupplierDeliveryNote { get; set; } // supplier's challan / delivery-note number
    public string? Notes { get; set; }
    public Guid ReceivedById { get; set; }
    public DateTime ReceivedUtc { get; set; }
    public string? IdempotencyKey { get; set; }
    public List<GoodsReceiptLine> Lines { get; set; } = [];
}

public class GoodsReceiptLine
{
    public int Id { get; set; }
    public Guid GoodsReceiptId { get; set; }
    public int PurchaseOrderLineId { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int LocationId { get; set; }               // where good units were put
    public WarehouseLocation Location { get; set; } = null!;
    public string BatchNo { get; set; } = "";
    public DateOnly? ExpiryDate { get; set; }
    public decimal QuantityShipped { get; set; }      // per the supplier's delivery note
    public decimal QuantityAccepted { get; set; }     // good, now sellable stock
    public decimal QuantityDamaged { get; set; }      // arrived broken: booked as damaged, never sellable
    public decimal QuantityMissing { get; set; }      // shipped − accepted − damaged
}

public enum ShipmentDirection { Inbound = 0, Outbound = 1 }

public enum ShipmentStatus
{
    Created = 0, Confirmed = 1, Picking = 2, Packed = 3, Dispatched = 4, InTransit = 5, OutForDelivery = 6, Delivered = 7, Exception = 8, Cancelled = 9,
}

/// <summary>Goods on the move. Inbound = supplier → our warehouse (M5). Outbound = our warehouse → customer (M6).</summary>
public class Shipment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Number { get; set; } = "";
    public ShipmentDirection Direction { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;
    public ShipmentStatus Status { get; set; }
    public string? Carrier { get; set; }
    public string? TrackingRef { get; set; }
    public DateTime ExpectedUtc { get; set; }        // expected arrival (inbound) / delivery (outbound)
    public DateTime? DispatchedUtc { get; set; }
    public DateTime? DeliveredUtc { get; set; }
    public string? Notes { get; set; }
    public Guid CreatedById { get; set; }
    public DateTime CreatedUtc { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
    public List<ShipmentStatusHistory> History { get; set; } = [];
}

public class ShipmentStatusHistory
{
    public long Id { get; set; }
    public Guid ShipmentId { get; set; }
    public ShipmentStatus? FromStatus { get; set; }
    public ShipmentStatus ToStatus { get; set; }
    public string? Note { get; set; }
    public Guid? ChangedById { get; set; }
    public DateTime ChangedUtc { get; set; }
}

public static class PurchaseMath
{
    /// <summary>
    /// One line: subtotal = qty × price, GST on the subtotal, each rounded to paise (half away from zero, as on
    /// Indian invoices). Rounding per line, then summing, matches what the supplier's invoice will show.
    /// </summary>
    public static (decimal Subtotal, decimal Tax, decimal Total) Line(decimal quantity, decimal unitPrice, decimal taxRatePercent)
    {
        if (quantity <= 0) throw new DomainException("Quantity must be positive.");
        if (unitPrice < 0) throw new DomainException("Price cannot be negative.");
        var subtotal = decimal.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero);
        var tax = decimal.Round(subtotal * taxRatePercent / 100m, 2, MidpointRounding.AwayFromZero);
        return (subtotal, tax, subtotal + tax);
    }
}

public static class PurchasingWorkflows
{
    public static readonly StateMachine<PurchaseOrderStatus> PurchaseOrder = new(new()
    {
        [PurchaseOrderStatus.Draft] = [PurchaseOrderStatus.PendingApproval, PurchaseOrderStatus.Cancelled],
        [PurchaseOrderStatus.PendingApproval] = [PurchaseOrderStatus.Approved, PurchaseOrderStatus.Rejected, PurchaseOrderStatus.Cancelled],
        [PurchaseOrderStatus.Rejected] = [PurchaseOrderStatus.Draft, PurchaseOrderStatus.Cancelled],                  // edit and resubmit
        [PurchaseOrderStatus.Approved] = [PurchaseOrderStatus.PartiallyReceived, PurchaseOrderStatus.Received, PurchaseOrderStatus.Cancelled],
        [PurchaseOrderStatus.PartiallyReceived] = [PurchaseOrderStatus.PartiallyReceived, PurchaseOrderStatus.Received, PurchaseOrderStatus.Closed],
    });

    // Inbound: supplier ships -> in transit -> arrives at our dock. Exceptions (delay, damage) can recover.
    public static readonly StateMachine<ShipmentStatus> InboundShipment = new(new()
    {
        [ShipmentStatus.Created] = [ShipmentStatus.InTransit, ShipmentStatus.Cancelled],
        [ShipmentStatus.InTransit] = [ShipmentStatus.Delivered, ShipmentStatus.Exception],
        [ShipmentStatus.Exception] = [ShipmentStatus.InTransit, ShipmentStatus.Delivered, ShipmentStatus.Cancelled],
    });
}
