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
