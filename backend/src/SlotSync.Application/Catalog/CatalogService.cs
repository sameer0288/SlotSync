using SlotSync.Domain.Access;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Enums;
using SlotSync.Domain.Exceptions;

namespace SlotSync.Application.Catalog;

public record CityDto(int Id, string Name, string Country, string TimeZoneId, int LocationCount, int SpaceCount);
public record CategoryDto(int Id, string Name);
public record LocationDto(int Id, string Name, string Address, string? Description, int CityId, string CityName,
    string TimeZoneId, Guid HostId, string HostName, bool IsActive, int SpaceCount);

public record SaveLocationRequest(
    [Required, StringLength(120, MinimumLength = 2)] string Name,
    [Required, StringLength(300)] string Address,
    [StringLength(2000)] string? Description,
    [Range(1, int.MaxValue)] int CityId,
    bool IsActive = true);

public class CatalogService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    public Task<List<CityDto>> CitiesAsync(CancellationToken ct) =>
        db.Cities.AsNoTracking().OrderBy(c => c.Name)
            .Select(c => new CityDto(c.Id, c.Name, c.Country, c.TimeZoneId,
                c.Locations.Count(l => l.IsActive),
                c.Locations.Where(l => l.IsActive).SelectMany(l => l.Resources).Count(r => r.IsActive)))
            .ToListAsync(ct);

    public Task<List<CategoryDto>> CategoriesAsync(CancellationToken ct) =>
        db.ResourceCategories.AsNoTracking().OrderBy(c => c.Name).Select(c => new CategoryDto(c.Id, c.Name)).ToListAsync(ct);

    // mine=true: a host sees only their buildings (including inactive ones).
    public Task<List<LocationDto>> LocationsAsync(int? cityId, bool mine, CancellationToken ct)
    {
        var q = db.Locations.AsNoTracking();
        if (mine)
        {
            var id = currentUser.RequireId();
            if (!currentUser.ManagesAllSpaces()) q = q.Where(l => l.HostId == id);
        }
        else q = q.Where(l => l.IsActive);
        if (cityId is not null) q = q.Where(l => l.CityId == cityId);

        return q.OrderBy(l => l.City.Name).ThenBy(l => l.Name).Select(Projection).ToListAsync(ct);
    }

    public async Task<LocationDto> CreateLocationAsync(SaveLocationRequest request, CancellationToken ct)
    {
        var hostId = currentUser.RequireId();
        if (!currentUser.ManagesAllSpaces() && !currentUser.Has(Permissions.WorkspaceHost)) throw new ForbiddenException();
        if (!await db.Cities.AnyAsync(c => c.Id == request.CityId, ct)) throw new DomainException("Unknown city.");

        var location = new Location { HostId = hostId };
        Apply(location, request);
        db.Locations.Add(location);
        await db.SaveChangesAsync(ct);
        db.Audit(hostId, "location.created", nameof(Location), location.Id, clock.UtcNow());
        await db.SaveChangesAsync(ct);
        return await GetAsync(location.Id, ct);
    }

    public async Task<LocationDto> UpdateLocationAsync(int id, SaveLocationRequest request, CancellationToken ct)
    {
        var location = await db.Locations.FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException(nameof(Location), id);
        currentUser.EnsureCanManage(location);
        if (!await db.Cities.AnyAsync(c => c.Id == request.CityId, ct)) throw new DomainException("Unknown city.");
        Apply(location, request);
        db.Audit(currentUser.UserId, "location.updated", nameof(Location), id, clock.UtcNow());
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    private Task<LocationDto> GetAsync(int id, CancellationToken ct) =>
        db.Locations.AsNoTracking().Where(l => l.Id == id).Select(Projection).FirstAsync(ct);

    private static void Apply(Location l, SaveLocationRequest r)
    {
        l.Name = r.Name.Trim();
        l.Address = r.Address.Trim();
        l.Description = r.Description;
        l.CityId = r.CityId;
        l.IsActive = r.IsActive;
    }

    private static readonly System.Linq.Expressions.Expression<Func<Location, LocationDto>> Projection =
        l => new LocationDto(l.Id, l.Name, l.Address, l.Description, l.CityId, l.City.Name, l.City.TimeZoneId,
            l.HostId, l.Host.FullName, l.IsActive, l.Resources.Count(r => r.IsActive));
}
