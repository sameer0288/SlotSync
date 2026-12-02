using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SlotSync.Application.Access;
using SlotSync.Application.Analytics;
using SlotSync.Application.Auth;
using SlotSync.Application.Availability;
using SlotSync.Application.Bookings;
using SlotSync.Application.Catalog;
using SlotSync.Application.Inventory;
using SlotSync.Application.Common;
using SlotSync.Application.Payments;
using SlotSync.Application.Resources;
using SlotSync.Application.Users;
using SlotSync.Domain.Enums;

namespace SlotSync.Application;

public static class DependencyInjection
{
    // "Scoped" = one instance per HTTP request (same lifetime as the DbContext they use).
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<AuthService>();
        services.AddScoped<UserService>();
        services.AddScoped<CatalogService>();
        services.AddScoped<ResourceService>();
        services.AddScoped<AvailabilityService>();
        services.AddScoped<BookingService>();
        services.AddScoped<PaymentService>();
        services.AddScoped<AnalyticsService>();
        services.AddScoped<AccessService>();
        services.AddScoped<RoleService>();
        services.AddScoped<WarehouseService>();
        services.AddScoped<ProductService>();
        services.AddScoped<StockLedger>();
        services.AddScoped<InventoryService>();
        services.AddScoped<StockDocumentService>();
        services.AddScoped<PurchasingService>();
        services.AddScoped<ShipmentService>();
        services.AddMemoryCache();
        services.AddSingleton(TimeProvider.System); // tests swap this for a fake clock
        return services;
    }
}

public static class BookingMaintenance
{
    // Bulk UPDATEs run directly in SQL (no entities loaded): UPDATE Bookings SET Status = 2 WHERE ...
    public static async Task<(int Expired, int Completed)> RunAsync(IAppDbContext db, DateTime nowUtc, CancellationToken ct)
    {
        var expired = await db.Bookings
            .Where(b => b.Status == BookingStatus.Pending && b.HoldExpiresUtc <= nowUtc)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BookingStatus.Cancelled).SetProperty(b => b.UpdatedAtUtc, nowUtc), ct);

        var completed = await db.Bookings
            .Where(b => b.Status == BookingStatus.Confirmed && b.EndUtc <= nowUtc)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BookingStatus.Completed).SetProperty(b => b.UpdatedAtUtc, nowUtc), ct);

        return (expired, completed);
    }
}
