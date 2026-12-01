using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Enums;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Rules;

namespace SlotSync.Application.Availability;

public record AvailabilitySearchRequest(
    DateOnly Date,
    [Range(15, 1440)] int DurationMinutes,
    [Range(1, 500)] int Attendees = 1,
    int? CityId = null,
    int? LocationId = null,
    int? CategoryId = null,
    TimeOnly? EarliestStart = null,
    TimeOnly? LatestEnd = null,
    [Range(1, 50)] int MaxSlotsPerResource = 8);

public record SlotDto(DateTime StartUtc, DateTime EndUtc);

public record ResourceSlotsDto(int ResourceId, string Name, string Category, int Capacity, long HourlyRateMinor, string Currency,
    long PriceForDurationMinor, string LocationName, string CityName, string TimeZoneId, string? ImageUrl, string? Amenities,
    List<SlotDto> Slots);

public record DayAvailabilityDto(int ResourceId, DateOnly Date, string TimeZoneId, int BufferMinutes,
    List<SlotDto> OpenWindows, List<SlotDto> Busy, List<SlotDto> Free);

public class AvailabilityService(IAppDbContext db, TimeProvider clock)
{
    private const int MaxResources = 60;
    private const int StepMinutes = 30;

    public async Task<List<ResourceSlotsDto>> SearchAsync(AvailabilitySearchRequest req, CancellationToken ct)
    {
        var now = clock.UtcNow();

        // Query 1: candidate resources (filters run in SQL).
        var query = db.Resources.AsNoTracking()
            .Where(r => r.IsActive && r.Location.IsActive && r.Capacity >= req.Attendees
                        && r.Policy.MinDurationMinutes <= req.DurationMinutes && r.Policy.MaxDurationMinutes >= req.DurationMinutes);
        if (req.CityId is not null) query = query.Where(r => r.Location.CityId == req.CityId);
        if (req.LocationId is not null) query = query.Where(r => r.LocationId == req.LocationId);
        if (req.CategoryId is not null) query = query.Where(r => r.CategoryId == req.CategoryId);

        var resources = await query
            .OrderBy(r => r.Capacity).ThenBy(r => r.HourlyRateMinor) // smallest fitting room first
            .Take(MaxResources)
            .Include(r => r.AvailabilityRules).Include(r => r.Location).ThenInclude(l => l.City).Include(r => r.Category)
            .ToListAsync(ct);
        if (resources.Count == 0) return [];

        // Open windows per resource for the requested local date (each city has its own time zone).
        var open = resources.ToDictionary(r => r.Id, r => Clip(
            SlotCalculator.OpenWindows(r.AvailabilityRules, req.Date, Clock.Zone(r.Location.City.TimeZoneId)),
            req, Clock.Zone(r.Location.City.TimeZoneId)));

        var all = open.Values.SelectMany(w => w).ToList();
        if (all.Count == 0) return [];
        var maxBuffer = TimeSpan.FromMinutes(resources.Max(r => r.Policy.BufferMinutes));
        var from = all.Min(w => w.Start) - maxBuffer;
        var to = all.Max(w => w.End) + maxBuffer;

        // Query 2: ALL busy intervals for ALL candidates in one round trip (avoids N+1: not one query per resource).
        var ids = resources.Select(r => r.Id).ToList();
        var busy = (await ActiveBookings(now)
                .Where(b => ids.Contains(b.ResourceId) && b.StartUtc < to && b.EndUtc > from)
                .Select(b => new { b.ResourceId, b.StartUtc, b.EndUtc })
                .ToListAsync(ct))
            .ToLookup(b => b.ResourceId, b => new TimeRange(b.StartUtc, b.EndUtc));

        var results = new List<ResourceSlotsDto>();
        foreach (var r in resources)
        {
            var free = SlotCalculator.FreeWindows(open[r.Id], busy[r.Id], r.Policy.BufferMinutes);
            var slots = SlotCalculator.Slots(free, req.DurationMinutes, StepMinutes, now.AddMinutes(BookingRules.SlotGranularityMinutes))
                .Where(s => s.Start <= now.AddDays(r.Policy.MaxAdvanceDays))
                .Take(req.MaxSlotsPerResource)
                .Select(s => new SlotDto(s.Start, s.End))
                .ToList();
            if (slots.Count == 0) continue;
            results.Add(new ResourceSlotsDto(r.Id, r.Name, r.Category.Name, r.Capacity, r.HourlyRateMinor, r.Currency,
                BookingRules.CalculatePrice(r.HourlyRateMinor, req.DurationMinutes), r.Location.Name, r.Location.City.Name,
                r.Location.City.TimeZoneId, r.ImageUrl, r.Amenities, slots));
        }
        return results;
    }

    public async Task<DayAvailabilityDto> ForResourceAsync(int resourceId, DateOnly date, CancellationToken ct)
    {
        var now = clock.UtcNow();
        var r = await db.Resources.AsNoTracking()
                    .Include(x => x.AvailabilityRules).Include(x => x.Location).ThenInclude(l => l.City)
                    .FirstOrDefaultAsync(x => x.Id == resourceId && x.IsActive, ct)
                ?? throw new NotFoundException(nameof(Resource), resourceId);

        var zone = Clock.Zone(r.Location.City.TimeZoneId);
        var open = SlotCalculator.OpenWindows(r.AvailabilityRules, date, zone);
        var dayStart = TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), zone);
        var dayEnd = TimeZoneInfo.ConvertTimeToUtc(date.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);
        var buffer = TimeSpan.FromMinutes(r.Policy.BufferMinutes);
        var (from, to) = (dayStart - buffer, dayEnd + buffer);

        var busy = (await ActiveBookings(now)
                .Where(b => b.ResourceId == resourceId && b.StartUtc < to && b.EndUtc > from)
                .OrderBy(b => b.StartUtc)
                .Select(b => new { b.StartUtc, b.EndUtc })
                .ToListAsync(ct))
            .Select(b => new TimeRange(b.StartUtc, b.EndUtc)).ToList();

        // Free time that is already in the past is not bookable.
        var free = SlotCalculator.FreeWindows(open, busy, r.Policy.BufferMinutes)
            .Select(w => w.Start < now ? w with { Start = now } : w)
            .Where(w => w.End > w.Start).ToList();

        static List<SlotDto> Map(IEnumerable<TimeRange> x) => x.Select(t => new SlotDto(t.Start, t.End)).ToList();
        return new DayAvailabilityDto(resourceId, date, r.Location.City.TimeZoneId, r.Policy.BufferMinutes, Map(open), Map(busy), Map(free));
    }

    private IQueryable<Booking> ActiveBookings(DateTime now) =>
        db.Bookings.AsNoTracking().Where(b => b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Completed
                                              || (b.Status == BookingStatus.Pending && b.HoldExpiresUtc > now));

    // Narrow open windows to the user's preferred local time range, e.g. "between 14:00 and 18:00".
    private static List<TimeRange> Clip(List<TimeRange> windows, AvailabilitySearchRequest req, TimeZoneInfo zone)
    {
        if (req.EarliestStart is null && req.LatestEnd is null) return windows;
        var lo = req.EarliestStart is { } e ? TimeZoneInfo.ConvertTimeToUtc(req.Date.ToDateTime(e), zone) : DateTime.MinValue;
        var hi = req.LatestEnd is { } l ? TimeZoneInfo.ConvertTimeToUtc(req.Date.ToDateTime(l), zone) : DateTime.MaxValue;
        return windows
            .Select(w => new TimeRange(w.Start > lo ? w.Start : lo, w.End < hi ? w.End : hi))
            .Where(w => w.End > w.Start).ToList();
    }
}
