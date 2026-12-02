using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using SlotSync.Application.Common;
using SlotSync.Domain.Access;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Inventory;

namespace SlotSync.Infrastructure.Persistence;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), IAppDbContext
{
    public DbSet<User> Users => Set<User>();
    public DbSet<City> Cities => Set<City>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<ResourceCategory> ResourceCategories => Set<ResourceCategory>();
    public DbSet<Resource> Resources => Set<Resource>();
    public DbSet<AvailabilityRule> AvailabilityRules => Set<AvailabilityRule>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<CalendarSyncJob> CalendarSyncJobs => Set<CalendarSyncJob>();
    public DbSet<DocumentSequence> DocumentSequences => Set<DocumentSequence>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> AppPermissions => Set<Permission>();
    public DbSet<UserRoleAssignment> UserRoles => Set<UserRoleAssignment>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<WarehouseLocation> WarehouseLocations => Set<WarehouseLocation>();
    public DbSet<UserWarehouse> UserWarehouses => Set<UserWarehouse>();
    public DbSet<ProductCategory> ProductCategories => Set<ProductCategory>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<InventoryBalance> InventoryBalances => Set<InventoryBalance>();
    public DbSet<InventoryTransaction> InventoryTransactions => Set<InventoryTransaction>();
    public DbSet<StockAdjustment> StockAdjustments => Set<StockAdjustment>();
    public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();
    public DbSet<StockCount> StockCounts => Set<StockCount>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<GoodsReceipt> GoodsReceipts => Set<GoodsReceipt>();
    public DbSet<Shipment> Shipments => Set<Shipment>();
    public DbSet<ShipmentStatusHistory> ShipmentStatusHistory => Set<ShipmentStatusHistory>();

    public Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        var attempt = 0;
        return Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            if (attempt++ > 0) ChangeTracker.Clear(); // a retry must not see entities from the failed attempt
            await using var tx = await Database.BeginTransactionAsync(token);
            try
            {
                var result = await work(token);
                await SaveChangesAsync(token);
                await tx.CommitAsync(token);
                return result;
            }
            catch
            {
                // The database rolls back (disposing without commit); forget the in-memory entities too, or the next
                // operation on this context would see rows that no longer exist (e.g. a document-number counter).
                ChangeTracker.Clear();
                throw;
            }
        }, ct);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // SQLite (fast tests only) stores decimal as TEXT, so "[TaxRatePercent] <= 100" would compare text to a number
        // and always fail. Those CHECKs are defence-in-depth on SQL Server; the app validates the same rules everywhere.
        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            var product = b.Entity<Product>().Metadata;
            foreach (var name in new[] { "CK_Products_Prices", "CK_Products_Tax" }) product.RemoveCheckConstraint(name);
            b.Entity<InventoryBalance>().Metadata.RemoveCheckConstraint("CK_InventoryBalances_NonNegative");
        }
    }

    // Every DateTime column is UTC. The converter stamps Kind=Utc on values read back,
    // so JSON serializes them with a trailing "Z" and the browser converts correctly.
    protected override void ConfigureConventions(ModelConfigurationBuilder c) =>
        c.Properties<DateTime>().HaveConversion<UtcConverter>();

    private class UtcConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
}

internal class UserConfig : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> e)
    {
        e.Property(x => x.FullName).HasMaxLength(100);
        e.Property(x => x.Email).HasMaxLength(256);
        e.Property(x => x.PasswordHash).HasMaxLength(500);
        e.HasIndex(x => x.Email).IsUnique();
    }
}

internal class CityConfig : IEntityTypeConfiguration<City>
{
    public void Configure(EntityTypeBuilder<City> e)
    {
        e.Property(x => x.Name).HasMaxLength(100);
        e.Property(x => x.Country).HasMaxLength(100);
        e.Property(x => x.TimeZoneId).HasMaxLength(64);
        e.HasIndex(x => new { x.Name, x.Country }).IsUnique();
    }
}

internal class LocationConfig : IEntityTypeConfiguration<Location>
{
    public void Configure(EntityTypeBuilder<Location> e)
    {
        e.Property(x => x.Name).HasMaxLength(120);
        e.Property(x => x.Address).HasMaxLength(300);
        e.Property(x => x.Description).HasMaxLength(2000);
        // Restrict: deleting a city or host must not silently delete buildings and their booking history.
        e.HasOne(x => x.City).WithMany(c => c.Locations).HasForeignKey(x => x.CityId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Host).WithMany().HasForeignKey(x => x.HostId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal class CategoryConfig : IEntityTypeConfiguration<ResourceCategory>
{
    public void Configure(EntityTypeBuilder<ResourceCategory> e)
    {
        e.Property(x => x.Name).HasMaxLength(60);
        e.HasIndex(x => x.Name).IsUnique();
    }
}

internal class ResourceConfig : IEntityTypeConfiguration<Resource>
{
    public void Configure(EntityTypeBuilder<Resource> e)
    {
        e.ToTable(t =>
        {
            t.HasCheckConstraint("CK_Resources_Capacity", "[Capacity] > 0");
            t.HasCheckConstraint("CK_Resources_Rate", "[HourlyRateMinor] >= 0");
        });
        e.Property(x => x.Name).HasMaxLength(120);
        e.Property(x => x.Description).HasMaxLength(2000);
        e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        e.Property(x => x.Amenities).HasMaxLength(500);
        e.Property(x => x.ImageUrl).HasMaxLength(500);
        e.Property(x => x.BookingVersion).IsConcurrencyToken();
        e.HasOne(x => x.Location).WithMany(l => l.Resources).HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.AvailabilityRules).WithOne().HasForeignKey(a => a.ResourceId).OnDelete(DeleteBehavior.Cascade);

        // Owned type = columns BufferMinutes, MinDurationMinutes, ... on the Resources table.
        e.OwnsOne(x => x.Policy, p =>
        {
            p.Property(x => x.BufferMinutes).HasColumnName("BufferMinutes");
            p.Property(x => x.MinDurationMinutes).HasColumnName("MinDurationMinutes");
            p.Property(x => x.MaxDurationMinutes).HasColumnName("MaxDurationMinutes");
            p.Property(x => x.MaxAdvanceDays).HasColumnName("MaxAdvanceDays");
            p.Property(x => x.FreeCancellationHours).HasColumnName("FreeCancellationHours");
        });
        e.Navigation(x => x.Policy).IsRequired();
    }
}

internal class BookingConfig : IEntityTypeConfiguration<Booking>
{
    public void Configure(EntityTypeBuilder<Booking> e)
    {
        e.ToTable(t => t.HasCheckConstraint("CK_Bookings_Time", "[EndUtc] > [StartUtc]"));
        e.Property(x => x.Purpose).HasMaxLength(500);
        e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        e.HasOne(x => x.Resource).WithMany(r => r.Bookings).HasForeignKey(x => x.ResourceId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.User).WithMany(u => u.Bookings).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);

        // Overlap check + calendar: WHERE ResourceId = @r AND StartUtc < @end AND EndUtc > @start.
        // Composite index: seek on ResourceId, range-scan StartUtc; INCLUDE avoids lookups for the other columns.
        e.HasIndex(x => new { x.ResourceId, x.StartUtc }).IncludeProperties(x => new { x.EndUtc, x.Status, x.HoldExpiresUtc });
        // "My bookings": WHERE UserId = @u ORDER BY StartUtc.
        e.HasIndex(x => new { x.UserId, x.StartUtc });
        // Analytics: WHERE StartUtc BETWEEN ... GROUP BY ... — covering index so the table itself is never read.
        e.HasIndex(x => x.StartUtc).IncludeProperties(x => new { x.Status, x.ResourceId, x.UserId, x.AmountMinor, x.DurationMinutes });
        // Maintenance job: WHERE Status = Pending AND HoldExpiresUtc <= now.
        e.HasIndex(x => new { x.Status, x.HoldExpiresUtc });
    }
}

internal class PaymentConfig : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> e)
    {
        e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        e.Property(x => x.Provider).HasMaxLength(50);
        e.Property(x => x.ProviderReference).HasMaxLength(100);
        e.Property(x => x.IdempotencyKey).HasMaxLength(100);
        e.Property(x => x.FailureReason).HasMaxLength(300);
        e.HasOne(x => x.Booking).WithMany(b => b.Payments).HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(x => x.IdempotencyKey).IsUnique();
        // At most ONE non-failed payment per booking (Status 2 = Failed). Database-level double-charge guard.
        e.HasIndex(x => x.BookingId, "UX_Payments_Booking_Active").IsUnique().HasFilter("[Status] <> 2");
        // Plain lookup index. The filtered index above can't serve "WHERE BookingId = @id" (no Status predicate),
        // so without this every booking list did a Payments scan per row. Measured: 46,831 -> see docs/PERFORMANCE.md.
        e.HasIndex(x => x.BookingId, "IX_Payments_BookingId").IncludeProperties(x => new { x.Status, x.CreatedAtUtc, x.RefundedAmountMinor });
    }
}

internal class AuditLogConfig : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> e)
    {
        e.Property(x => x.Action).HasMaxLength(100);
        e.Property(x => x.EntityType).HasMaxLength(50);
        e.Property(x => x.EntityId).HasMaxLength(64);
        e.Property(x => x.Details).HasMaxLength(1000);
        e.HasIndex(x => x.CreatedAtUtc);
    }
}

internal class RoleConfig : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> e)
    {
        e.Property(x => x.Name).HasMaxLength(60);
        e.Property(x => x.Description).HasMaxLength(300);
        e.HasIndex(x => x.Name).IsUnique();
        e.HasMany(x => x.Permissions).WithOne().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal class PermissionConfig : IEntityTypeConfiguration<Permission>
{
    public void Configure(EntityTypeBuilder<Permission> e)
    {
        e.ToTable("Permissions");
        e.Property(x => x.Code).HasMaxLength(60);
        e.Property(x => x.Module).HasMaxLength(40);
        e.Property(x => x.Description).HasMaxLength(200);
        e.HasIndex(x => x.Code).IsUnique();
    }
}

internal class RolePermissionConfig : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> e)
    {
        e.ToTable("RolePermissions");
        e.HasKey(x => new { x.RoleId, x.PermissionId });
        e.HasOne(x => x.Permission).WithMany().HasForeignKey(x => x.PermissionId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal class UserRoleConfig : IEntityTypeConfiguration<UserRoleAssignment>
{
    public void Configure(EntityTypeBuilder<UserRoleAssignment> e)
    {
        e.ToTable("UserRoles");
        e.HasKey(x => new { x.UserId, x.RoleId });
        e.HasOne<User>().WithMany(u => u.Roles).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        // Restrict: a role still assigned to users can't be deleted (RoleService checks first, the FK is the backstop).
        e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
        e.HasIndex(x => x.RoleId);
    }
}

internal class DocumentSequenceConfig : IEntityTypeConfiguration<DocumentSequence>
{
    public void Configure(EntityTypeBuilder<DocumentSequence> e)
    {
        e.HasKey(x => new { x.Prefix, x.Year });
        e.Property(x => x.Prefix).HasMaxLength(10);
    }
}

internal class CalendarSyncJobConfig : IEntityTypeConfiguration<CalendarSyncJob>
{
    public void Configure(EntityTypeBuilder<CalendarSyncJob> e)
    {
        e.Property(x => x.ExternalEventId).HasMaxLength(200);
        e.Property(x => x.LastError).HasMaxLength(1000);
        e.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(x => new { x.Status, x.NextAttemptUtc });
    }
}
