using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Inventory;

namespace SlotSync.Infrastructure.Persistence;

internal class WarehouseConfig : IEntityTypeConfiguration<Warehouse>
{
    public void Configure(EntityTypeBuilder<Warehouse> e)
    {
        e.Property(x => x.Code).HasMaxLength(20);
        e.Property(x => x.Name).HasMaxLength(120);
        e.Property(x => x.Address).HasMaxLength(300);
        e.HasIndex(x => x.Code).IsUnique();
        e.HasOne(x => x.City).WithMany().HasForeignKey(x => x.CityId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Locations).WithOne().HasForeignKey(l => l.WarehouseId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal class WarehouseLocationConfig : IEntityTypeConfiguration<WarehouseLocation>
{
    public void Configure(EntityTypeBuilder<WarehouseLocation> e)
    {
        e.ToTable(t => t.HasCheckConstraint("CK_WarehouseLocations_Capacity", "[CapacityUnits] >= 0"));
        e.Property(x => x.Code).HasMaxLength(20);
        e.Property(x => x.Zone).HasMaxLength(10);
        e.HasIndex(x => new { x.WarehouseId, x.Code }).IsUnique(); // "A-01-03" is unique per warehouse, not globally
    }
}

internal class UserWarehouseConfig : IEntityTypeConfiguration<UserWarehouse>
{
    public void Configure(EntityTypeBuilder<UserWarehouse> e)
    {
        e.HasKey(x => new { x.UserId, x.WarehouseId });
        e.HasOne<User>().WithMany(u => u.Warehouses).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal class ProductCategoryConfig : IEntityTypeConfiguration<ProductCategory>
{
    public void Configure(EntityTypeBuilder<ProductCategory> e)
    {
        e.Property(x => x.Name).HasMaxLength(80);
        e.Property(x => x.Description).HasMaxLength(300);
        e.HasIndex(x => x.Name).IsUnique();
    }
}

internal class InventoryBalanceConfig : IEntityTypeConfiguration<InventoryBalance>
{
    public void Configure(EntityTypeBuilder<InventoryBalance> e)
    {
        // Last line of defence: even a buggy code path cannot store negative or over-reserved stock.
        e.ToTable(t => t.HasCheckConstraint("CK_InventoryBalances_NonNegative",
            "[OnHand] >= 0 AND [Reserved] >= 0 AND [Damaged] >= 0 AND [Reserved] <= [OnHand]"));
        e.Property(x => x.BatchNo).HasMaxLength(40);
        e.Property(x => x.OnHand).HasPrecision(18, 3);
        e.Property(x => x.Reserved).HasPrecision(18, 3);
        e.Property(x => x.Damaged).HasPrecision(18, 3);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Location).WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);

        e.HasIndex(x => new { x.ProductId, x.LocationId, x.BatchNo }).IsUnique(); // one balance per product/bin/batch
        // "Stock in warehouse W" + reservation lookups; INCLUDE makes them index-only.
        e.HasIndex(x => new { x.WarehouseId, x.ProductId }).IncludeProperties(x => new { x.OnHand, x.Reserved, x.Damaged, x.ExpiryDate });
        e.HasIndex(x => x.ExpiryDate).HasFilter("[ExpiryDate] IS NOT NULL"); // expiring-stock alerts (M8)
    }
}

internal class InventoryTransactionConfig : IEntityTypeConfiguration<InventoryTransaction>
{
    public void Configure(EntityTypeBuilder<InventoryTransaction> e)
    {
        e.Property(x => x.BatchNo).HasMaxLength(40);
        e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        foreach (var p in new[] { nameof(InventoryTransaction.OnHandDelta), nameof(InventoryTransaction.ReservedDelta), nameof(InventoryTransaction.DamagedDelta),
                     nameof(InventoryTransaction.OnHandAfter), nameof(InventoryTransaction.ReservedAfter), nameof(InventoryTransaction.DamagedAfter) })
            e.Property<decimal>(p).HasPrecision(18, 3);
        e.Property(x => x.UnitCost).HasPrecision(18, 2);
        e.Property(x => x.SourceType).HasMaxLength(40);
        e.Property(x => x.SourceId).HasMaxLength(64);
        e.Property(x => x.Reference).HasMaxLength(40);
        e.Property(x => x.Note).HasMaxLength(300);
        e.Property(x => x.IdempotencyKey).HasMaxLength(100);
        e.HasOne<InventoryBalance>().WithMany().HasForeignKey(x => x.BalanceId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Location).WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);

        e.HasIndex(x => new { x.WarehouseId, x.CreatedUtc }).IncludeProperties(x => new { x.Type, x.OnHandDelta, x.ProductId }); // stock-flow chart
        e.HasIndex(x => new { x.ProductId, x.CreatedUtc });   // product history
        e.HasIndex(x => new { x.SourceType, x.SourceId });    // "what did document X move?"
        e.HasIndex(x => x.BalanceId);
        e.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL");
    }
}

internal class StockAdjustmentConfig : IEntityTypeConfiguration<StockAdjustment>
{
    public void Configure(EntityTypeBuilder<StockAdjustment> e)
    {
        e.Property(x => x.Number).HasMaxLength(20);
        e.Property(x => x.Note).HasMaxLength(500);
        e.Property(x => x.DecisionNote).HasMaxLength(500);
        e.Property(x => x.Reason).HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        e.HasIndex(x => x.Number).IsUnique();
        e.HasIndex(x => new { x.Status, x.WarehouseId });
        e.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.AdjustmentId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal class StockAdjustmentLineConfig : IEntityTypeConfiguration<StockAdjustmentLine>
{
    public void Configure(EntityTypeBuilder<StockAdjustmentLine> e)
    {
        e.Property(x => x.BatchNo).HasMaxLength(40);
        e.Property(x => x.QuantityChange).HasPrecision(18, 3);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Location).WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal class StockTransferConfig : IEntityTypeConfiguration<StockTransfer>
{
    public void Configure(EntityTypeBuilder<StockTransfer> e)
    {
        e.ToTable(t => t.HasCheckConstraint("CK_StockTransfers_DifferentWarehouses", "[FromWarehouseId] <> [ToWarehouseId]"));
        e.Property(x => x.Number).HasMaxLength(20);
        e.Property(x => x.Note).HasMaxLength(500);
        e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        e.HasIndex(x => x.Number).IsUnique();
        e.HasIndex(x => x.Status);
        e.HasOne(x => x.FromWarehouse).WithMany().HasForeignKey(x => x.FromWarehouseId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.ToWarehouse).WithMany().HasForeignKey(x => x.ToWarehouseId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.TransferId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal class StockTransferLineConfig : IEntityTypeConfiguration<StockTransferLine>
{
    public void Configure(EntityTypeBuilder<StockTransferLine> e)
    {
        e.Property(x => x.BatchNo).HasMaxLength(40);
        e.Property(x => x.Quantity).HasPrecision(18, 3);
        e.Property(x => x.QuantityReceived).HasPrecision(18, 3);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.FromLocation).WithMany().HasForeignKey(x => x.FromLocationId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<WarehouseLocation>().WithMany().HasForeignKey(x => x.ToLocationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal class StockCountConfig : IEntityTypeConfiguration<StockCount>
{
    public void Configure(EntityTypeBuilder<StockCount> e)
    {
        e.Property(x => x.Number).HasMaxLength(20);
        e.Property(x => x.Zone).HasMaxLength(10);
        e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        e.HasIndex(x => x.Number).IsUnique();
        e.HasIndex(x => new { x.Status, x.WarehouseId });
        e.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.StockCountId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal class StockCountLineConfig : IEntityTypeConfiguration<StockCountLine>
{
    public void Configure(EntityTypeBuilder<StockCountLine> e)
    {
        e.Property(x => x.BatchNo).HasMaxLength(40);
        e.Property(x => x.SystemQuantity).HasPrecision(18, 3);
        e.Property(x => x.CountedQuantity).HasPrecision(18, 3);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Location).WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal class SupplierConfig : IEntityTypeConfiguration<Supplier>
{
    public void Configure(EntityTypeBuilder<Supplier> e)
    {
        e.Property(x => x.Code).HasMaxLength(20);
        e.Property(x => x.Name).HasMaxLength(160);
        e.Property(x => x.ContactName).HasMaxLength(100);
        e.Property(x => x.Email).HasMaxLength(256);
        e.Property(x => x.Phone).HasMaxLength(20);
        e.Property(x => x.TaxId).HasMaxLength(15);
        e.Property(x => x.Address).HasMaxLength(300);
        e.Property(x => x.City).HasMaxLength(80);
        e.HasIndex(x => x.Code).IsUnique();
        e.HasIndex(x => x.Name);
    }
}

internal class PurchaseOrderConfig : IEntityTypeConfiguration<PurchaseOrder>
{
    public void Configure(EntityTypeBuilder<PurchaseOrder> e)
    {
        e.Property(x => x.Number).HasMaxLength(20);
        e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.Notes).HasMaxLength(1000);
        e.Property(x => x.StatusReason).HasMaxLength(500);
        e.Property(x => x.Subtotal).HasPrecision(18, 2);
        e.Property(x => x.TaxTotal).HasPrecision(18, 2);
        e.Property(x => x.Total).HasPrecision(18, 2);
        e.Property(x => x.Version).IsConcurrencyToken();
        e.HasIndex(x => x.Number).IsUnique();
        e.HasIndex(x => new { x.Status, x.ExpectedDate });   // "open / delayed purchase orders"
        e.HasIndex(x => new { x.SupplierId, x.CreatedUtc });
        e.HasIndex(x => new { x.WarehouseId, x.Status });
        e.HasOne(x => x.Supplier).WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.PurchaseOrderId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal class PurchaseOrderLineConfig : IEntityTypeConfiguration<PurchaseOrderLine>
{
    public void Configure(EntityTypeBuilder<PurchaseOrderLine> e)
    {
        e.Property(x => x.QuantityOrdered).HasPrecision(18, 3);
        e.Property(x => x.QuantityReceived).HasPrecision(18, 3);
        e.Property(x => x.UnitPrice).HasPrecision(18, 2);
        e.Property(x => x.TaxRatePercent).HasPrecision(5, 2);
        e.Property(x => x.LineSubtotal).HasPrecision(18, 2);
        e.Property(x => x.LineTax).HasPrecision(18, 2);
        e.Property(x => x.LineTotal).HasPrecision(18, 2);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        e.HasIndex(x => new { x.PurchaseOrderId, x.ProductId }).IsUnique(); // one line per product per order
    }
}

internal class GoodsReceiptConfig : IEntityTypeConfiguration<GoodsReceipt>
{
    public void Configure(EntityTypeBuilder<GoodsReceipt> e)
    {
        e.Property(x => x.Number).HasMaxLength(20);
        e.Property(x => x.SupplierDeliveryNote).HasMaxLength(60);
        e.Property(x => x.Notes).HasMaxLength(500);
        e.Property(x => x.IdempotencyKey).HasMaxLength(100);
        e.HasIndex(x => x.Number).IsUnique();
        e.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL");
        e.HasIndex(x => new { x.WarehouseId, x.ReceivedUtc });
        e.HasOne(x => x.PurchaseOrder).WithMany().HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.GoodsReceiptId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal class GoodsReceiptLineConfig : IEntityTypeConfiguration<GoodsReceiptLine>
{
    public void Configure(EntityTypeBuilder<GoodsReceiptLine> e)
    {
        e.Property(x => x.BatchNo).HasMaxLength(40);
        foreach (var p in new[] { nameof(GoodsReceiptLine.QuantityShipped), nameof(GoodsReceiptLine.QuantityAccepted), nameof(GoodsReceiptLine.QuantityDamaged), nameof(GoodsReceiptLine.QuantityMissing) })
            e.Property<decimal>(p).HasPrecision(18, 3);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Location).WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<PurchaseOrderLine>().WithMany().HasForeignKey(x => x.PurchaseOrderLineId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal class ShipmentConfig : IEntityTypeConfiguration<Shipment>
{
    public void Configure(EntityTypeBuilder<Shipment> e)
    {
        e.Property(x => x.Number).HasMaxLength(20);
        e.Property(x => x.Direction).HasConversion<string>().HasMaxLength(10);
        e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.Carrier).HasMaxLength(80);
        e.Property(x => x.TrackingRef).HasMaxLength(80);
        e.Property(x => x.Notes).HasMaxLength(500);
        e.Property(x => x.Version).IsConcurrencyToken();
        e.HasIndex(x => x.Number).IsUnique();
        e.HasIndex(x => new { x.Status, x.ExpectedUtc });     // shipment timeline + "late" list
        e.HasIndex(x => new { x.Direction, x.WarehouseId, x.Status });
        e.HasOne(x => x.PurchaseOrder).WithMany().HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.History).WithOne().HasForeignKey(h => h.ShipmentId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal class ShipmentStatusHistoryConfig : IEntityTypeConfiguration<ShipmentStatusHistory>
{
    public void Configure(EntityTypeBuilder<ShipmentStatusHistory> e)
    {
        e.ToTable("ShipmentStatusHistory");
        e.Property(x => x.FromStatus).HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.ToStatus).HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.Note).HasMaxLength(300);
        e.HasIndex(x => new { x.ShipmentId, x.ChangedUtc });
    }
}

internal class ProductConfig : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> e)
    {
        e.ToTable(t =>
        {
            t.HasCheckConstraint("CK_Products_Prices", "[PurchasePrice] >= 0 AND [SellingPrice] >= 0");
            t.HasCheckConstraint("CK_Products_Tax", "[TaxRatePercent] >= 0 AND [TaxRatePercent] <= 100");
        });
        e.Property(x => x.Sku).HasMaxLength(40);
        e.Property(x => x.Barcode).HasMaxLength(14);
        e.Property(x => x.Name).HasMaxLength(160);
        e.Property(x => x.Description).HasMaxLength(2000);
        e.Property(x => x.ImageUrl).HasMaxLength(500);
        e.Property(x => x.Unit).HasConversion<string>().HasMaxLength(20); // readable in SQL: 'Kilogram' not 1
        e.Property(x => x.PurchasePrice).HasPrecision(18, 2);
        e.Property(x => x.SellingPrice).HasPrecision(18, 2);
        e.Property(x => x.TaxRatePercent).HasPrecision(5, 2);
        e.Property(x => x.ReorderLevel).HasPrecision(18, 3);
        e.Property(x => x.Version).IsConcurrencyToken();
        e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);

        e.HasIndex(x => x.Sku).IsUnique();
        // Unique only when present: many products have no barcode (NULL), and NULLs must not collide.
        e.HasIndex(x => x.Barcode).IsUnique().HasFilter("[Barcode] IS NOT NULL");
        e.HasIndex(x => new { x.CategoryId, x.IsActive });
        e.HasIndex(x => x.Name);
    }
}
