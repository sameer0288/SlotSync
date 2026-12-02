using SlotSync.Domain.Rules;

namespace SlotSync.Domain.Inventory;

/// <summary>
/// Current stock of one product in one bin (and batch). Only ever changed by the stock ledger, never by a form.
///   OnHand   = sellable physical quantity
///   Reserved = part of OnHand promised to orders (Reserved ≤ OnHand)
///   Damaged  = physical but NOT sellable (kept apart so it can never be picked)
///   Available = OnHand − Reserved
/// </summary>
public class InventoryBalance
{
    public long Id { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int WarehouseId { get; set; }
    public int LocationId { get; set; }
    public WarehouseLocation Location { get; set; } = null!;
    public string BatchNo { get; set; } = ""; // "" = not batch-tracked (non-null keeps the unique index simple)
    public DateOnly? ExpiryDate { get; set; }
    public decimal OnHand { get; set; }
    public decimal Reserved { get; set; }
    public decimal Damaged { get; set; }
    public DateTime LastMovementUtc { get; set; }
}

public enum MovementType
{
    Receipt = 0, Issue = 1, AdjustmentIn = 2, AdjustmentOut = 3, TransferOut = 4, TransferIn = 5,
    MoveOut = 6, MoveIn = 7, Reserve = 8, Release = 9, Damage = 10, CountCorrection = 11,
}

/// <summary>
/// Append-only ledger: one row per balance change, with the deltas AND the resulting values.
/// Never updated or deleted; a mistake is corrected by a new row. Invariant: balance = Σ deltas.
/// </summary>
public class InventoryTransaction
{
    public long Id { get; set; }
    public long BalanceId { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int WarehouseId { get; set; }
    public int LocationId { get; set; }
    public WarehouseLocation Location { get; set; } = null!;
    public string BatchNo { get; set; } = "";
    public MovementType Type { get; set; }
    public decimal OnHandDelta { get; set; }
    public decimal ReservedDelta { get; set; }
    public decimal DamagedDelta { get; set; }
    public decimal OnHandAfter { get; set; }
    public decimal ReservedAfter { get; set; }
    public decimal DamagedAfter { get; set; }
    public decimal? UnitCost { get; set; }
    public string SourceType { get; set; } = ""; // "StockIn", "StockAdjustment", "StockTransfer", "StockCount", "SalesOrder", ...
    public string SourceId { get; set; } = "";
    public string? Reference { get; set; }       // human document number, e.g. ADJ-2026-000012
    public string? Note { get; set; }
    public string? IdempotencyKey { get; set; }  // retried requests return the first result instead of moving stock twice
    public Guid? UserId { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public enum AdjustmentReason { Damaged = 0, Lost = 1, Found = 2, Expired = 3, Correction = 4 }
public enum AdjustmentStatus { PendingApproval = 0, Approved = 1, Rejected = 2 }

// A requested stock change that a second person approves (segregation of duties) before it touches stock.
public class StockAdjustment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Number { get; set; } = "";
    public int WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;
    public AdjustmentReason Reason { get; set; }
    public string? Note { get; set; }
    public AdjustmentStatus Status { get; set; }
    public Guid RequestedById { get; set; }
    public DateTime RequestedUtc { get; set; }
    public Guid? DecidedById { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public string? DecisionNote { get; set; }
    public List<StockAdjustmentLine> Lines { get; set; } = [];
}

public class StockAdjustmentLine
{
    public int Id { get; set; }
    public Guid AdjustmentId { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int LocationId { get; set; }
    public WarehouseLocation Location { get; set; } = null!;
    public string BatchNo { get; set; } = "";
    public decimal QuantityChange { get; set; } // signed: -3 = remove three
}

public enum TransferStatus { Requested = 0, InTransit = 1, Received = 2, Cancelled = 3 }

// Stock leaves the source on dispatch and arrives at the destination on receipt; in between it is "in transit".
public class StockTransfer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Number { get; set; } = "";
    public int FromWarehouseId { get; set; }
    public Warehouse FromWarehouse { get; set; } = null!;
    public int ToWarehouseId { get; set; }
    public Warehouse ToWarehouse { get; set; } = null!;
    public TransferStatus Status { get; set; }
    public string? Note { get; set; }
    public Guid CreatedById { get; set; }
    public DateTime CreatedUtc { get; set; }
    public Guid? DispatchedById { get; set; }
    public DateTime? DispatchedUtc { get; set; }
    public Guid? ReceivedById { get; set; }
    public DateTime? ReceivedUtc { get; set; }
    public List<StockTransferLine> Lines { get; set; } = [];
}

public class StockTransferLine
{
    public int Id { get; set; }
    public Guid TransferId { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int FromLocationId { get; set; }
    public WarehouseLocation FromLocation { get; set; } = null!;
    public string BatchNo { get; set; } = "";
    public DateOnly? ExpiryDate { get; set; } // captured on dispatch so the batch keeps its expiry at the destination
    public decimal Quantity { get; set; }
    public decimal? QuantityReceived { get; set; }
    public int? ToLocationId { get; set; }
}

public enum StockCountStatus { Open = 0, Posted = 1, Cancelled = 2 }

// Physical count: snapshot the system quantity, people count the shelves, posting books the difference.
public class StockCount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Number { get; set; } = "";
    public int WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;
    public string? Zone { get; set; }
    public StockCountStatus Status { get; set; }
    public Guid CreatedById { get; set; }
    public DateTime CreatedUtc { get; set; }
    public Guid? PostedById { get; set; }
    public DateTime? PostedUtc { get; set; }
    public List<StockCountLine> Lines { get; set; } = [];
}

public class StockCountLine
{
    public int Id { get; set; }
    public Guid StockCountId { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int LocationId { get; set; }
    public WarehouseLocation Location { get; set; } = null!;
    public string BatchNo { get; set; } = "";
    public decimal SystemQuantity { get; set; }  // OnHand when the count was opened
    public decimal? CountedQuantity { get; set; } // null = not counted yet (ignored on posting)
}

public static class InventoryWorkflows
{
    public static readonly StateMachine<AdjustmentStatus> Adjustment = new(new()
    {
        [AdjustmentStatus.PendingApproval] = [AdjustmentStatus.Approved, AdjustmentStatus.Rejected],
    });

    public static readonly StateMachine<TransferStatus> Transfer = new(new()
    {
        [TransferStatus.Requested] = [TransferStatus.InTransit, TransferStatus.Cancelled],
        [TransferStatus.InTransit] = [TransferStatus.Received],
    });

    public static readonly StateMachine<StockCountStatus> Count = new(new()
    {
        [StockCountStatus.Open] = [StockCountStatus.Posted, StockCountStatus.Cancelled],
    });
}
