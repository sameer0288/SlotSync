using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Inventory;

namespace SlotSync.Application.Inventory;

public record WarehouseDto(int Id, string Code, string Name, string Address, int CityId, string CityName, bool IsActive,
    int LocationCount, int CapacityUnits, DateTime CreatedAtUtc);

public record SaveWarehouseRequest(
    [Required, RegularExpression("^[A-Z0-9-]{2,20}$", ErrorMessage = "Code: 2-20 uppercase letters, digits or dashes.")] string Code,
    [Required, StringLength(120, MinimumLength = 2)] string Name,
    [Required, StringLength(300)] string Address,
    [Range(1, int.MaxValue)] int CityId,
    bool IsActive = true);

public record WarehouseRef(int Id, string Code, string Name);

public record WarehouseLocationDto(int Id, int WarehouseId, string Code, string Zone, LocationType Type, int CapacityUnits, bool IsActive);

public record SaveWarehouseLocationRequest(
    [Required, RegularExpression("^[A-Z0-9-]{1,20}$", ErrorMessage = "Code: 1-20 uppercase letters, digits or dashes.")] string Code,
    [Required, RegularExpression("^[A-Z0-9]{1,10}$", ErrorMessage = "Zone: 1-10 uppercase letters or digits.")] string Zone,
    LocationType Type,
    [Range(0, 100_000)] int CapacityUnits,
    bool IsActive = true);

// "Zone A, aisles 1-4, levels 1-5" -> A-01-01 ... A-04-05 (20 bins) in one call.
public record GenerateLocationsRequest(
    [Required, RegularExpression("^[A-Z0-9]{1,10}$")] string Zone,
    [Range(1, 50)] int Aisles,
    [Range(1, 20)] int Levels,
    [Range(1, 100_000)] int CapacityUnitsEach);

public class WarehouseService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    private const int MaxLocationsPerWarehouse = 2_000;

    public Task<List<WarehouseDto>> ListAsync(bool includeInactive, CancellationToken ct)
    {
        var q = Scoped();
        if (!includeInactive) q = q.Where(w => w.IsActive);
        return q.OrderBy(w => w.Code).Select(Projection).ToListAsync(ct);
    }

    // Transfer destinations: any active warehouse, code + name only (a scoped user can send stock to a DC they don't manage).
    public Task<List<WarehouseRef>> DestinationsAsync(CancellationToken ct) =>
        db.Warehouses.AsNoTracking().Where(w => w.IsActive).OrderBy(w => w.Code).Select(w => new WarehouseRef(w.Id, w.Code, w.Name)).ToListAsync(ct);

    public async Task<WarehouseDto> GetAsync(int id, CancellationToken ct)
    {
        currentUser.EnsureWarehouse(id);
        return await db.Warehouses.AsNoTracking().Where(w => w.Id == id).Select(Projection).FirstOrDefaultAsync(ct)
               ?? throw new NotFoundException(nameof(Warehouse), id);
    }

    public async Task<WarehouseDto> CreateAsync(SaveWarehouseRequest r, CancellationToken ct)
    {
        await Validate(r, null, ct);
        var w = new Warehouse { CreatedAtUtc = clock.UtcNow() };
        Apply(w, r);
        db.Warehouses.Add(w);
        await db.SaveChangesAsync(ct);
        db.Audit(currentUser.UserId, "warehouse.created", nameof(Warehouse), w.Id, clock.UtcNow(), w.Code);
        await db.SaveChangesAsync(ct);
        return await GetAsync(w.Id, ct);
    }

    public async Task<WarehouseDto> UpdateAsync(int id, SaveWarehouseRequest r, CancellationToken ct)
    {
        currentUser.EnsureWarehouse(id);
        var w = await db.Warehouses.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(nameof(Warehouse), id);
        await Validate(r, id, ct);
        Apply(w, r);
        db.Audit(currentUser.UserId, "warehouse.updated", nameof(Warehouse), id, clock.UtcNow(), r.IsActive ? null : "deactivated");
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<List<WarehouseLocationDto>> LocationsAsync(int warehouseId, CancellationToken ct)
    {
        await EnsureExists(warehouseId, ct);
        return await db.WarehouseLocations.AsNoTracking().Where(l => l.WarehouseId == warehouseId)
            .OrderBy(l => l.Type).ThenBy(l => l.Code)
            .Select(l => new WarehouseLocationDto(l.Id, l.WarehouseId, l.Code, l.Zone, l.Type, l.CapacityUnits, l.IsActive))
            .ToListAsync(ct);
    }

    public async Task<WarehouseLocationDto> AddLocationAsync(int warehouseId, SaveWarehouseLocationRequest r, CancellationToken ct)
    {
        await EnsureExists(warehouseId, ct);
        if (await db.WarehouseLocations.AnyAsync(l => l.WarehouseId == warehouseId && l.Code == r.Code, ct))
            throw new ConflictException($"Location {r.Code} already exists in this warehouse.");
        if (await db.WarehouseLocations.CountAsync(l => l.WarehouseId == warehouseId, ct) >= MaxLocationsPerWarehouse)
            throw new DomainException($"A warehouse can have at most {MaxLocationsPerWarehouse} locations.");
        var l = new WarehouseLocation { WarehouseId = warehouseId };
        ApplyLocation(l, r);
        db.WarehouseLocations.Add(l);
        await db.SaveChangesAsync(ct);
        return ToDto(l);
    }

    public async Task<WarehouseLocationDto> UpdateLocationAsync(int warehouseId, int locationId, SaveWarehouseLocationRequest r, CancellationToken ct)
    {
        await EnsureExists(warehouseId, ct);
        var l = await db.WarehouseLocations.FirstOrDefaultAsync(x => x.Id == locationId && x.WarehouseId == warehouseId, ct)
                ?? throw new NotFoundException(nameof(WarehouseLocation), locationId);
        if (await db.WarehouseLocations.AnyAsync(x => x.WarehouseId == warehouseId && x.Code == r.Code && x.Id != locationId, ct))
            throw new ConflictException($"Location {r.Code} already exists in this warehouse.");
        ApplyLocation(l, r);
        await db.SaveChangesAsync(ct);
        return ToDto(l);
    }

    /// <summary>Creates a grid of storage bins; codes that already exist are skipped (safe to re-run).</summary>
    public async Task<List<WarehouseLocationDto>> GenerateLocationsAsync(int warehouseId, GenerateLocationsRequest r, CancellationToken ct)
    {
        await EnsureExists(warehouseId, ct);
        var codes = (from a in Enumerable.Range(1, r.Aisles) from lv in Enumerable.Range(1, r.Levels) select $"{r.Zone}-{a:D2}-{lv:D2}").ToList();
        var existing = await db.WarehouseLocations.Where(l => l.WarehouseId == warehouseId && codes.Contains(l.Code)).Select(l => l.Code).ToListAsync(ct);
        var toAdd = codes.Except(existing).Select(c => new WarehouseLocation
            { WarehouseId = warehouseId, Code = c, Zone = r.Zone, Type = LocationType.Storage, CapacityUnits = r.CapacityUnitsEach }).ToList();
        if (await db.WarehouseLocations.CountAsync(l => l.WarehouseId == warehouseId, ct) + toAdd.Count > MaxLocationsPerWarehouse)
            throw new DomainException($"A warehouse can have at most {MaxLocationsPerWarehouse} locations.");
        db.WarehouseLocations.AddRange(toAdd);
        db.Audit(currentUser.UserId, "warehouse.locations_generated", nameof(Warehouse), warehouseId, clock.UtcNow(), $"{toAdd.Count} in zone {r.Zone}");
        await db.SaveChangesAsync(ct);
        return toAdd.Select(ToDto).ToList();
    }

    // Users without warehouse.all only ever see their assigned warehouses.
    private IQueryable<Warehouse> Scoped()
    {
        var q = db.Warehouses.AsNoTracking();
        return currentUser.AllowedWarehouses() is { } ids ? q.Where(w => ids.Contains(w.Id)) : q;
    }

    private async Task EnsureExists(int warehouseId, CancellationToken ct)
    {
        currentUser.EnsureWarehouse(warehouseId);
        if (!await db.Warehouses.AnyAsync(w => w.Id == warehouseId, ct)) throw new NotFoundException(nameof(Warehouse), warehouseId);
    }

    private async Task Validate(SaveWarehouseRequest r, int? id, CancellationToken ct)
    {
        if (!await db.Cities.AnyAsync(c => c.Id == r.CityId, ct)) throw new DomainException("Unknown city.");
        if (await db.Warehouses.AnyAsync(w => w.Code == r.Code && w.Id != id, ct)) throw new ConflictException($"Warehouse code {r.Code} is already used.");
    }

    private static void Apply(Warehouse w, SaveWarehouseRequest r)
    {
        w.Code = r.Code;
        w.Name = r.Name.Trim();
        w.Address = r.Address.Trim();
        w.CityId = r.CityId;
        w.IsActive = r.IsActive;
    }

    private static void ApplyLocation(WarehouseLocation l, SaveWarehouseLocationRequest r)
    {
        l.Code = r.Code;
        l.Zone = r.Zone;
        l.Type = r.Type;
        l.CapacityUnits = r.CapacityUnits;
        l.IsActive = r.IsActive;
    }

    private static WarehouseLocationDto ToDto(WarehouseLocation l) => new(l.Id, l.WarehouseId, l.Code, l.Zone, l.Type, l.CapacityUnits, l.IsActive);

    private static readonly System.Linq.Expressions.Expression<Func<Warehouse, WarehouseDto>> Projection = w => new WarehouseDto(
        w.Id, w.Code, w.Name, w.Address, w.CityId, w.City.Name, w.IsActive,
        w.Locations.Count(l => l.IsActive),
        w.Locations.Where(l => l.IsActive && l.Type == LocationType.Storage).Sum(l => l.CapacityUnits),
        w.CreatedAtUtc);
}
