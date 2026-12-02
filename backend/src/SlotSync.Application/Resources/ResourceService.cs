using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Enums;
using SlotSync.Domain.Exceptions;

namespace SlotSync.Application.Resources;

public record ResourceQuery(
    int? CityId = null, int? LocationId = null, int? CategoryId = null, int? MinCapacity = null,
    string? Search = null, bool Mine = false, string? Sort = null, int Page = 1, int PageSize = 12);

public record ResourceListItemDto(int Id, string Name, string Category, int Capacity, long HourlyRateMinor, string Currency,
    int LocationId, string LocationName, string CityName, string? ImageUrl, string? Amenities, bool IsActive);

public record PolicyDto(
    [Range(0, 240)] int BufferMinutes,
    [Range(15, 1440)] int MinDurationMinutes,
    [Range(15, 1440)] int MaxDurationMinutes,
    [Range(1, 365)] int MaxAdvanceDays,
    [Range(0, 720)] int FreeCancellationHours);

public record AvailabilityRuleDto(DayOfWeek DayOfWeek, TimeOnly OpenTime, TimeOnly CloseTime);

public record ResourceDetailDto(int Id, string Name, string? Description, int CategoryId, string Category, int Capacity,
    long HourlyRateMinor, string Currency, string? Amenities, string? ImageUrl, bool IsActive,
    int LocationId, string LocationName, string Address, string CityName, string TimeZoneId, Guid HostId, string HostName,
    PolicyDto Policy, List<AvailabilityRuleDto> AvailabilityRules);

public record SaveResourceRequest(
    [Required, StringLength(120, MinimumLength = 2)] string Name,
    [StringLength(2000)] string? Description,
    [Range(1, int.MaxValue)] int LocationId,
    [Range(1, int.MaxValue)] int CategoryId,
    [Range(1, 500)] int Capacity,
    [Range(0, 100_000_000)] long HourlyRateMinor,
    [StringLength(500)] string? Amenities,
    [StringLength(500), Url] string? ImageUrl,
    bool IsActive,
    [Required] PolicyDto Policy,
    List<AvailabilityRuleDto>? AvailabilityRules);

public record BusyBlockDto(DateTime StartUtc, DateTime EndUtc, BookingStatus Status, Guid? BookingId, string? BookedBy, string? Purpose);

public class ResourceService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    public Task<PagedResult<ResourceListItemDto>> SearchAsync(ResourceQuery q, CancellationToken ct)
    {
        // IQueryable: nothing runs yet. Each Where() adds to the SQL WHERE clause.
        IQueryable<Resource> query = db.Resources.AsNoTracking();

        if (q.Mine)
        {
            var id = currentUser.RequireId();
            if (!currentUser.ManagesAllSpaces()) query = query.Where(r => r.Location.HostId == id);
        }
        else query = query.Where(r => r.IsActive && r.Location.IsActive);

        if (q.CityId is not null) query = query.Where(r => r.Location.CityId == q.CityId);
        if (q.LocationId is not null) query = query.Where(r => r.LocationId == q.LocationId);
        if (q.CategoryId is not null) query = query.Where(r => r.CategoryId == q.CategoryId);
        if (q.MinCapacity is not null) query = query.Where(r => r.Capacity >= q.MinCapacity);
        if (!string.IsNullOrWhiteSpace(q.Search))
            query = query.Where(r => r.Name.Contains(q.Search) || r.Location.Name.Contains(q.Search));

        query = q.Sort switch
        {
            "price" => query.OrderBy(r => r.HourlyRateMinor).ThenBy(r => r.Id),
            "price_desc" => query.OrderByDescending(r => r.HourlyRateMinor).ThenBy(r => r.Id),
            "capacity" => query.OrderByDescending(r => r.Capacity).ThenBy(r => r.Id),
            _ => query.OrderBy(r => r.Location.City.Name).ThenBy(r => r.Name).ThenBy(r => r.Id),
        };

        // Projection: SQL selects only these columns, joins replace Include(). No N+1.
        return query
            .Select(r => new ResourceListItemDto(r.Id, r.Name, r.Category.Name, r.Capacity, r.HourlyRateMinor, r.Currency,
                r.LocationId, r.Location.Name, r.Location.City.Name, r.ImageUrl, r.Amenities, r.IsActive))
            .ToPagedAsync(q.Page, q.PageSize, ct);
    }

    public async Task<ResourceDetailDto> GetAsync(int id, CancellationToken ct)
    {
        var dto = await db.Resources.AsNoTracking().Where(r => r.Id == id)
            .Select(r => new ResourceDetailDto(r.Id, r.Name, r.Description, r.CategoryId, r.Category.Name, r.Capacity,
                r.HourlyRateMinor, r.Currency, r.Amenities, r.ImageUrl, r.IsActive,
                r.LocationId, r.Location.Name, r.Location.Address, r.Location.City.Name, r.Location.City.TimeZoneId,
                r.Location.HostId, r.Location.Host.FullName,
                new PolicyDto(r.Policy.BufferMinutes, r.Policy.MinDurationMinutes, r.Policy.MaxDurationMinutes,
                    r.Policy.MaxAdvanceDays, r.Policy.FreeCancellationHours),
                r.AvailabilityRules.OrderBy(a => a.DayOfWeek).ThenBy(a => a.OpenTime)
                    .Select(a => new AvailabilityRuleDto(a.DayOfWeek, a.OpenTime, a.CloseTime)).ToList()))
            .FirstOrDefaultAsync(ct) ?? throw new NotFoundException(nameof(Resource), id);

        var canManage = currentUser.ManagesAllSpaces() || dto.HostId == currentUser.UserId;
        if (!dto.IsActive && !canManage) throw new NotFoundException(nameof(Resource), id);
        return dto;
    }

    public async Task<ResourceDetailDto> CreateAsync(SaveResourceRequest request, CancellationToken ct)
    {
        var location = await LoadManageableLocation(request.LocationId, ct);
        await EnsureCategoryExists(request.CategoryId, ct);
        var resource = new Resource { Location = location };
        Apply(resource, request);
        db.Resources.Add(resource);
        await db.SaveChangesAsync(ct);
        db.Audit(currentUser.UserId, "resource.created", nameof(Resource), resource.Id, clock.UtcNow());
        await db.SaveChangesAsync(ct);
        return await GetAsync(resource.Id, ct);
    }

    public async Task<ResourceDetailDto> UpdateAsync(int id, SaveResourceRequest request, CancellationToken ct)
    {
        var resource = await db.Resources.Include(r => r.Location).Include(r => r.AvailabilityRules)
            .FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(nameof(Resource), id);
        currentUser.EnsureCanManage(resource.Location);
        if (request.LocationId != resource.LocationId)
            resource.Location = await LoadManageableLocation(request.LocationId, ct);
        await EnsureCategoryExists(request.CategoryId, ct);

        Apply(resource, request);
        db.Audit(currentUser.UserId, "resource.updated", nameof(Resource), id, clock.UtcNow());
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    // Soft delete: past bookings, invoices and analytics still reference this resource.
    public async Task DeactivateAsync(int id, CancellationToken ct)
    {
        var resource = await db.Resources.Include(r => r.Location).FirstOrDefaultAsync(r => r.Id == id, ct)
                       ?? throw new NotFoundException(nameof(Resource), id);
        currentUser.EnsureCanManage(resource.Location);
        resource.IsActive = false;
        db.Audit(currentUser.UserId, "resource.deactivated", nameof(Resource), id, clock.UtcNow());
        await db.SaveChangesAsync(ct);
    }

    // Busy blocks for the calendar. Members see only "Booked"; owners/admins see who and why.
    public async Task<List<BusyBlockDto>> ScheduleAsync(int id, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        fromUtc = Clock.AsUtc(fromUtc);
        toUtc = Clock.AsUtc(toUtc);
        if (toUtc <= fromUtc || toUtc - fromUtc > TimeSpan.FromDays(31))
            throw new DomainException("Range must be between 0 and 31 days.");

        var hostId = await db.Resources.Where(r => r.Id == id).Select(r => (Guid?)r.Location.HostId).FirstOrDefaultAsync(ct)
                     ?? throw new NotFoundException(nameof(Resource), id);
        var details = currentUser.ManagesAllSpaces() || hostId == currentUser.UserId;
        var me = currentUser.UserId;
        var now = clock.UtcNow();

        return await db.Bookings.AsNoTracking()
            .Where(b => b.ResourceId == id && b.StartUtc < toUtc && b.EndUtc > fromUtc)
            .Where(b => b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Completed
                        || (b.Status == BookingStatus.Pending && b.HoldExpiresUtc > now))
            .OrderBy(b => b.StartUtc)
            .Select(b => new BusyBlockDto(b.StartUtc, b.EndUtc, b.Status,
                details || b.UserId == me ? b.Id : null,
                details || b.UserId == me ? b.User.FullName : null,
                details || b.UserId == me ? b.Purpose : null))
            .ToListAsync(ct);
    }

    private async Task<Location> LoadManageableLocation(int locationId, CancellationToken ct)
    {
        var location = await db.Locations.FirstOrDefaultAsync(l => l.Id == locationId, ct)
                       ?? throw new DomainException("Unknown location.");
        currentUser.EnsureCanManage(location);
        return location;
    }

    private async Task EnsureCategoryExists(int categoryId, CancellationToken ct)
    {
        if (!await db.ResourceCategories.AnyAsync(c => c.Id == categoryId, ct)) throw new DomainException("Unknown category.");
    }

    private static void Apply(Resource r, SaveResourceRequest req)
    {
        if (req.Policy.MinDurationMinutes > req.Policy.MaxDurationMinutes)
            throw new DomainException("Minimum duration cannot exceed maximum duration.");
        var rules = req.AvailabilityRules is { Count: > 0 } ? req.AvailabilityRules : DefaultHours();
        if (rules.Any(a => a.CloseTime <= a.OpenTime))
            throw new DomainException("Each opening window must close after it opens.");

        r.Name = req.Name.Trim();
        r.Description = req.Description;
        r.CategoryId = req.CategoryId;
        r.Capacity = req.Capacity;
        r.HourlyRateMinor = req.HourlyRateMinor;
        r.Amenities = req.Amenities;
        r.ImageUrl = req.ImageUrl;
        r.IsActive = req.IsActive;
        // Mutate the owned object instead of replacing it: EF then issues a plain UPDATE of those columns.
        r.Policy.BufferMinutes = req.Policy.BufferMinutes;
        r.Policy.MinDurationMinutes = req.Policy.MinDurationMinutes;
        r.Policy.MaxDurationMinutes = req.Policy.MaxDurationMinutes;
        r.Policy.MaxAdvanceDays = req.Policy.MaxAdvanceDays;
        r.Policy.FreeCancellationHours = req.Policy.FreeCancellationHours;
        r.AvailabilityRules.Clear(); // EF deletes the old rows (orphans) and inserts the new ones
        r.AvailabilityRules.AddRange(rules.Select(a => new AvailabilityRule
            { DayOfWeek = a.DayOfWeek, OpenTime = a.OpenTime, CloseTime = a.CloseTime }));
    }

    public static List<AvailabilityRuleDto> DefaultHours() =>
        Enum.GetValues<DayOfWeek>().Where(d => d is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            .Select(d => new AvailabilityRuleDto(d, new TimeOnly(8, 0), new TimeOnly(20, 0)))
            .Append(new AvailabilityRuleDto(DayOfWeek.Saturday, new TimeOnly(9, 0), new TimeOnly(17, 0)))
            .ToList();
}
