# Database design — Warehouse & Logistics

> **Implemented so far (M1–M4):** DocumentSequences; Roles, Permissions, RolePermissions, UserRoles; Warehouses, WarehouseLocations, UserWarehouses, ProductCategories, Products; InventoryBalances, InventoryTransactions, StockAdjustments(+Lines), StockTransfers(+Lines), StockCounts(+Lines); Suppliers, PurchaseOrders(+Lines), GoodsReceipts(+Lines), Shipments, ShipmentStatusHistory (inbound). Everything else below is planned.
> - **Purchasing (M5):** PO lines carry their own computed subtotal/GST/total (rounded per line, half away from zero) and the header sums them — the server always recalculates; `PurchaseOrders.Version` is a concurrency token so two GRNs (or a stale screen) can't act on the same PO at once. GRN lines record shipped / accepted / damaged / missing; only accepted units count toward the PO, damaged units are booked as Damaged stock at the quarantine location. `GoodsReceipts.IdempotencyKey` is filtered-unique. One `Shipments` table serves both directions (`Direction`), with an append-only `ShipmentStatusHistory`.
>
> **Deviations from the original proposal (and why):**
> - Products use a `Guid Version` concurrency token (rotated on every save) instead of SQL `rowversion`: identical behaviour on SQL Server, and it also works on SQLite, which the fast tests use. Same pattern as `Resource.BookingVersion`.
> - `Warehouses.CapacityUnits` is **not stored**: capacity = Σ active storage-bin capacity, computed in the query (no duplicated value to drift).
> - `WarehouseLocations` gained `Type` (Storage / Receiving / Dispatch / Quarantine) for putaway and damaged goods.
> - `ProductCategories.ParentId` dropped for now (flat list is enough; add when a real hierarchy is needed).
> - `Products.Unit` stored as text (`'Kilogram'`) so the table is readable in SQL tools.
> - Decimal CHECK constraints are applied on SQL Server only; SQLite stores decimals as text and can't compare them.
> - **InventoryBalances:** no `rowversion` needed — every write is a single conditional `UPDATE ... WHERE OnHand + @d >= 0 AND (OnHand + @d) - (Reserved + @r) >= 0` (D6), so there is no read-then-write to protect. `BatchNo` is `''` (not NULL) when untracked, so the unique index (Product, Location, Batch) behaves the same on every database. `OnHand` = sellable; `Damaged` is a separate bucket that can never be picked or reserved.
> - **InventoryTransactions** store deltas **and** after-values for OnHand/Reserved/Damaged, plus `IdempotencyKey` (filtered unique) so a retried stock-in/out/move posts once.
> - **Transfer lines** carry the batch's expiry so it survives the move; receipt records `QuantityReceived` (shortage = sent − received).
> - **Stock counts** snapshot `SystemQuantity` at opening; posting books (counted − snapshot) onto the current balance, so stock moved during counting is not overwritten.
> - Status/enum columns in the inventory tables are stored as text (`'PendingApproval'`) for readable SQL.

Same SQL Server database, same `AppDbContext`, new EF migrations. Existing tables are untouched except `Users` (roles move to `UserRoles`, D14). Conventions: `int` identity keys for reference data, `Guid` for documents; UTC `datetime2`; money `decimal(18,2)`; quantity `decimal(18,3)`; `rowversion` where rows are edited concurrently.

```mermaid
erDiagram
  Role ||--o{ RolePermission : grants
  Permission ||--o{ RolePermission : in
  User ||--o{ UserRole : has
  Role ||--o{ UserRole : assigned
  User ||--o{ UserWarehouse : scoped_to
  Warehouse ||--o{ UserWarehouse : ""
  Warehouse ||--o{ WarehouseLocation : has
  ProductCategory ||--o{ Product : groups
  Product ||--o{ InventoryBalance : stocked_as
  Warehouse ||--o{ InventoryBalance : holds
  WarehouseLocation ||--o{ InventoryBalance : bin
  InventoryBalance ||--o{ InventoryTransaction : ledger
  StockAdjustment ||--o{ StockAdjustmentLine : lines
  StockTransfer ||--o{ StockTransferLine : lines
  Supplier ||--o{ PurchaseOrder : supplies
  PurchaseOrder ||--o{ PurchaseOrderLine : lines
  PurchaseOrder ||--o{ GoodsReceipt : received_by
  GoodsReceipt ||--o{ GoodsReceiptLine : lines
  Customer ||--o{ SalesOrder : places
  SalesOrder ||--o{ SalesOrderLine : lines
  SalesOrder ||--o{ Shipment : fulfilled_by
  Shipment ||--o{ ShipmentLine : lines
  Shipment ||--o{ ShipmentStatusHistory : history
  SalesOrder ||--o{ CustomerReturn : returned
  PurchaseOrder ||--o{ SupplierReturn : returned
  Invoice ||--o{ InvoiceLine : lines
  Invoice ||--o{ InvoicePayment : settled_by
```

## Tables (key columns, constraints, indexes)

### Access control
| Table | Columns | Constraints / indexes |
|---|---|---|
| Roles | Id, Name, Description, IsSystem | UX(Name) |
| Permissions | Id, Code (`inventory.adjust`), Module | UX(Code) |
| RolePermissions | RoleId, PermissionId | PK(RoleId, PermissionId) |
| UserRoles | UserId, RoleId | PK(UserId, RoleId) |
| UserWarehouses | UserId, WarehouseId | PK(UserId, WarehouseId) |

### Master data
| Table | Columns | Constraints / indexes |
|---|---|---|
| Warehouses | Id, Code, Name, Address, CityId (FK existing Cities), CapacityUnits, IsActive | UX(Code) |
| WarehouseLocations | Id, WarehouseId, Code (`A-01-03`), Zone (A/B/C), CapacityUnits, IsActive | UX(WarehouseId, Code) |
| ProductCategories | Id, Name, ParentId? | UX(Name) |
| Products | Id, Sku, Barcode?, Name, CategoryId, Unit, PurchasePrice, SellingPrice, TaxRatePercent, ReorderLevel, TracksExpiry, ImageUrl?, IsActive, RowVersion | UX(Sku), UX(Barcode) filtered NOT NULL, IX(CategoryId, IsActive) |
| Suppliers / Customers | Id, Code, Name, Email, Phone, TaxId (GSTIN)?, BillingAddress, ShippingAddress (customers), PaymentTermsDays, IsActive | UX(Code) |

### Inventory
| Table | Columns | Constraints / indexes |
|---|---|---|
| InventoryBalances | Id, ProductId, WarehouseId, LocationId, BatchNo?, ExpiryDate?, OnHand, Reserved, Damaged, LastMovementUtc, RowVersion | UX(ProductId, LocationId, BatchNo); CHECK(OnHand ≥ 0 AND Reserved ≥ 0 AND Reserved ≤ OnHand AND Damaged ≥ 0); IX(WarehouseId, ProductId) INCLUDE(OnHand, Reserved) |
| InventoryTransactions (append-only) | Id bigint, BalanceId, ProductId, WarehouseId, Type (Receipt, Issue, AdjustmentIn/Out, TransferOut/In, Reserve, Release, ReturnIn, Damage, Reconcile), Quantity (signed), BalanceAfter, UnitCost, SourceType, SourceId, UserId, CreatedUtc | IX(ProductId, CreatedUtc); IX(WarehouseId, CreatedUtc) INCLUDE(Type, Quantity) for stock-flow chart; IX(SourceType, SourceId) |
| StockAdjustments (+Lines) | Id, Number, WarehouseId, Reason, Status (Draft, PendingApproval, Approved, Rejected), RequestedBy, ApprovedBy?, Lines(ProductId, LocationId, QtyChange) | UX(Number) |
| StockTransfers (+Lines) | Id, Number, FromWarehouseId, ToWarehouseId, Status (Draft, Approved, InTransit, Received, Cancelled), Lines(ProductId, Qty, QtyReceived) | CHECK(From ≠ To) |
| StockCounts (+Lines) | Id, Number, WarehouseId, Status (Open, Counted, Posted), Lines(ProductId, LocationId, SystemQty, CountedQty) | reconciliation; posting creates `Reconcile` transactions |

### Inbound / outbound
| Table | Key columns | Notes |
|---|---|---|
| PurchaseOrders (+Lines) | Number, SupplierId, WarehouseId, Status (Draft, PendingApproval, Approved, PartiallyReceived, Received, Closed, Cancelled, Rejected), ExpectedDate, Subtotal, TaxTotal, Total, CreatedBy, ApprovedBy, IdempotencyKey?, RowVersion; Lines(ProductId, QtyOrdered, QtyReceived, UnitPrice, TaxRate, LineTotal) | IX(Status, ExpectedDate) for "delayed POs"; CHECK(QtyReceived ≤ QtyOrdered × (1 + tolerance)) in domain |
| GoodsReceipts (+Lines) | Number, PurchaseOrderId, WarehouseId, ReceivedUtc, ReceivedBy; Lines(PoLineId, QtyReceived, QtyDamaged, QtyMissing, LocationId, BatchNo, ExpiryDate) | posting = Receipt (+ Damage) transactions, PO line `QtyReceived` += in one transaction |
| SalesOrders (+Lines) | Number, CustomerId, WarehouseId, Status (Draft, Confirmed, Picking, Packed, PartiallyShipped, Shipped, Delivered, Cancelled), totals as PO, RowVersion; Lines(ProductId, Qty, QtyReserved, QtyShipped, UnitPrice, DiscountPercent, TaxRate) | confirm = reserve stock (atomic) |
| Shipments (+Lines, StatusHistory) | Number, Direction (Inbound/Outbound), SalesOrderId? / PurchaseOrderId?, WarehouseId, Carrier, DriverName?, TrackingRef?, DispatchedUtc?, ExpectedDeliveryUtc, Status (Created, Confirmed, Picking, Packed, Dispatched, InTransit, OutForDelivery, Delivered, Exception, Cancelled) | IX(Status, ExpectedDeliveryUtc) for timeline; history rows on every transition |
| CustomerReturns / SupplierReturns (+Lines) | Number, source order, Reason, Status (Requested, Received, Inspected, Closed), Lines(ProductId, Qty, Condition (Sellable/Damaged), Disposition (Restock/Scrap/ReturnToSupplier), RefundStatus) | damaged never goes to sellable stock — goes to `Damaged` |

### Finance
| Table | Key columns | Notes |
|---|---|---|
| Invoices (+Lines) | Number, Type (Purchase/Sales), SupplierId?/CustomerId?, SourceOrderId, IssueDate, DueDate, Subtotal, DiscountTotal, TaxTotal, Total, AmountPaid, Status (Draft, Issued, PartiallyPaid, Paid, Void), RowVersion | CHECK(AmountPaid ≤ Total); IX(Type, Status, DueDate) for outstanding |
| InvoicePayments | InvoiceId, Amount, Method, Reference, PaidUtc, RecordedBy, IdempotencyKey | UX(IdempotencyKey) |
| DocumentSequences | Prefix, Year, NextValue | PK(Prefix, Year) |

`AmountPaid` is a stored derived value (Σ payments) kept for fast outstanding-balance queries; updated in the same transaction as each payment — a justified denormalization (same reason `Bookings.DurationMinutes` exists).

## Consistency rules
1. Stock changes only through `InventoryService` (one method per transaction type); controllers never set quantities.
2. Each operation: begin transaction → atomic conditional UPDATE of balance(s) → insert ledger row(s) with `BalanceAfter` → update document → audit → commit. Any failure rolls back everything.
3. Negative stock forbidden by CHECK constraint **and** conditional update (configurable allowance off by default).
4. Invariant test: for every balance, `OnHand = Σ ledger quantities` (non-reservation types).
5. Deletes: master data is deactivated (soft); posted documents are never deleted — they are cancelled/voided with a reversing entry.

## Seed data (planned)
3 warehouses (Bengaluru, Mumbai, Delhi NCR) × ~40 bins in zones A/B/C; 15 categories; ~200 products (some tracking expiry); 25 suppliers; 40 customers; ~90 days of POs/GRNs/SOs/shipments/returns/invoices **generated by calling the real services**, so balances equal the ledger by construction. Users for every role (`<role>@slotsync.dev`).

## TMS tables (M10–M12)
Carriers, Vehicles, Drivers, Trips, TripStops, ProofOfDelivery, TripEvents, FreightRateCards, TripCosts, plus `WeightKg`/`VolumeM3` on Products. Columns, constraints and indexes: [TMS_PLAN.md](TMS_PLAN.md#2-entities).
