using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using SlotSync.Domain.Access;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Inventory;
using SlotSync.Domain.Enums;

namespace SlotSync.Application.Common;

// The Application layer talks to "a database" through this interface.
// Infrastructure's AppDbContext implements it with SQL Server; tests implement it with SQLite.
public interface IAppDbContext
{
    DbSet<User> Users { get; }
    DbSet<City> Cities { get; }
    DbSet<Location> Locations { get; }
    DbSet<ResourceCategory> ResourceCategories { get; }
    DbSet<Resource> Resources { get; }
    DbSet<AvailabilityRule> AvailabilityRules { get; }
    DbSet<Booking> Bookings { get; }
    DbSet<Payment> Payments { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<CalendarSyncJob> CalendarSyncJobs { get; }
    DbSet<DocumentSequence> DocumentSequences { get; }
    DbSet<Role> Roles { get; }
    DbSet<Permission> AppPermissions { get; }
    DbSet<UserRoleAssignment> UserRoles { get; }
    DbSet<Warehouse> Warehouses { get; }
    DbSet<WarehouseLocation> WarehouseLocations { get; }
    DbSet<UserWarehouse> UserWarehouses { get; }
    DbSet<ProductCategory> ProductCategories { get; }
    DbSet<Product> Products { get; }
    DbSet<InventoryBalance> InventoryBalances { get; }
    DbSet<InventoryTransaction> InventoryTransactions { get; }
    DbSet<StockAdjustment> StockAdjustments { get; }
    DbSet<StockTransfer> StockTransfers { get; }
    DbSet<StockCount> StockCounts { get; }
    DbSet<Supplier> Suppliers { get; }
    DbSet<PurchaseOrder> PurchaseOrders { get; }
    DbSet<PurchaseOrderLine> PurchaseOrderLines { get; }
    DbSet<GoodsReceipt> GoodsReceipts { get; }
    DbSet<Shipment> Shipments { get; }
    DbSet<ShipmentStatusHistory> ShipmentStatusHistory { get; }
    ChangeTracker ChangeTracker { get; }
    Task<int> SaveChangesAsync(CancellationToken ct = default);

    /// <summary>
    /// Runs <paramref name="work"/> in one database transaction: everything commits or nothing does.
    /// Goes through EF's execution strategy, so a transient failure (e.g. a dropped connection) retries the
    /// WHOLE unit from the start with a clean change tracker. <paramref name="work"/> must therefore be safe
    /// to re-run: no external calls (payments, emails) inside it.
    /// </summary>
    Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);
}

// Who is calling, and what may they do? Implemented in the API layer: id from the JWT,
// permissions loaded from the database per request (never from the token, so revocation is quick).
public interface ICurrentUser
{
    Guid? UserId { get; }
    bool Has(string permission);
    IReadOnlyCollection<int> AssignedWarehouseIds { get; } // only meaningful without warehouse.all
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string hash, string password);
}

public interface ITokenService
{
    (string Token, DateTime ExpiresAtUtc) CreateToken(User user);
}

public record ChargeRequest(Guid PaymentId, long AmountMinor, string Currency, string IdempotencyKey, string? TestOutcome);
public record GatewayResult(bool Success, string? Reference, string? Error);

public interface IPaymentGateway
{
    string Name { get; }
    Task<GatewayResult> ChargeAsync(ChargeRequest request, CancellationToken ct);
    Task<GatewayResult> RefundAsync(string providerReference, long amountMinor, string idempotencyKey, CancellationToken ct);
}

public record CalendarEvent(Guid BookingId, string Title, string Location, DateTime StartUtc, DateTime EndUtc, string AttendeeEmail);

public interface ICalendarProvider
{
    string Name { get; }
    Task<string> CreateEventAsync(CalendarEvent e, CancellationToken ct);
    Task UpdateEventAsync(string externalEventId, CalendarEvent e, CancellationToken ct);
    Task DeleteEventAsync(string externalEventId, CancellationToken ct);
}

public class AuthenticationFailedException(string message) : Exception(message);
