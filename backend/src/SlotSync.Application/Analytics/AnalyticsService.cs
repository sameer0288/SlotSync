using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Enums;
using SlotSync.Domain.Exceptions;

namespace SlotSync.Application.Analytics;

public record AnalyticsRange(DateTime? FromUtc = null, DateTime? ToUtc = null);

public record OverviewDto(DateTime FromUtc, DateTime ToUtc, int TotalBookings, int CompletedOrConfirmed, int Cancelled,
    double CancellationRate, long RevenueMinor, double BookedHours, int ActiveResources, int ActiveMembers, double UtilizationPercent);

public record DayCountDto(DateOnly Date, int Bookings, int Cancelled, long RevenueMinor);
public record HourCountDto(int Hour, int Bookings);
public record ResourceUtilizationDto(int ResourceId, string Name, string LocationName, string CityName, int Bookings,
    double BookedHours, double AvailableHours, double UtilizationPercent, long RevenueMinor);
public record CityStatsDto(string CityName, int Bookings, long RevenueMinor, double BookedHours, double UtilizationPercent);

/// <summary>
/// Computed on demand with GROUP BY queries. Every query is filtered by date range first, which hits
/// the (Status, StartUtc) index. Fine for tens of thousands of rows; for millions you would pre-aggregate
/// into a daily summary table (see docs/ARCHITECTURE.md).
/// </summary>
public class AnalyticsService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    private static readonly BookingStatus[] Realized = [BookingStatus.Confirmed, BookingStatus.Completed];

    public async Task<OverviewDto> OverviewAsync(AnalyticsRange range, CancellationToken ct)
    {
        var (from, to) = Resolve(range);
        var q = Scoped(from, to);

        // One query with conditional aggregates instead of five separate COUNT queries.
        var s = await q.GroupBy(_ => 1).Select(g => new
        {
            Total = g.Count(),
            Realized = g.Count(b => b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Completed),
            Cancelled = g.Count(b => b.Status == BookingStatus.Cancelled),
            Revenue = g.Where(b => b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Completed).Sum(b => (long?)b.AmountMinor) ?? 0,
            Minutes = g.Where(b => b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Completed).Sum(b => (long?)b.DurationMinutes) ?? 0,
        }).FirstOrDefaultAsync(ct);

        var members = await q.Select(b => b.UserId).Distinct().CountAsync(ct);
        var available = await AvailableMinutesByResource(from, to, ct);
        var bookedHours = (s?.Minutes ?? 0) / 60.0;
        var availableHours = available.Values.Sum() / 60.0;

        return new OverviewDto(from, to, s?.Total ?? 0, s?.Realized ?? 0, s?.Cancelled ?? 0,
            s is { Total: > 0 } ? Math.Round(100.0 * s.Cancelled / s.Total, 1) : 0,
            s?.Revenue ?? 0, Math.Round(bookedHours, 1), available.Count, members,
            availableHours > 0 ? Math.Round(100 * bookedHours / availableHours, 1) : 0);
    }

    public async Task<List<DayCountDto>> BookingsByDayAsync(AnalyticsRange range, CancellationToken ct)
    {
        var (from, to) = Resolve(range);
        var rows = await Scoped(from, to)
            .GroupBy(b => b.StartUtc.Date) // SQL Server: CONVERT(date, StartUtc). Shortcut: UTC day, fine for a single-region (IST) catalogue.
            .Select(g => new
            {
                Date = g.Key,
                Bookings = g.Count(),
                Cancelled = g.Count(b => b.Status == BookingStatus.Cancelled),
                Revenue = g.Where(b => b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Completed).Sum(b => (long?)b.AmountMinor) ?? 0,
            })
            .OrderBy(x => x.Date)
            .ToListAsync(ct);
        return rows.Select(r => new DayCountDto(DateOnly.FromDateTime(r.Date), r.Bookings, r.Cancelled, r.Revenue)).ToList();
    }

    // Peak hours in each city's LOCAL time: group by (time zone, UTC hour) in SQL, shift to local in memory.
    public async Task<List<HourCountDto>> PeakHoursAsync(AnalyticsRange range, CancellationToken ct)
    {
        var (from, to) = Resolve(range);
        var rows = await Scoped(from, to)
            .Where(b => Realized.Contains(b.Status))
            .GroupBy(b => new { b.Resource.Location.City.TimeZoneId, b.StartUtc.Hour })
            .Select(g => new { g.Key.TimeZoneId, g.Key.Hour, Count = g.Count() })
            .ToListAsync(ct);

        // shortcut: uses each zone's offset at range start; ignores DST changes inside the range. Fine for IST (no DST).
        var counts = new int[24];
        foreach (var r in rows)
        {
            var offset = Clock.Zone(r.TimeZoneId).GetUtcOffset(from);
            var local = (int)((r.Hour + offset.TotalHours) % 24 + 24) % 24;
            counts[local] += r.Count;
        }
        return counts.Select((c, h) => new HourCountDto(h, c)).ToList();
    }

    public async Task<List<ResourceUtilizationDto>> ResourceUtilizationAsync(AnalyticsRange range, CancellationToken ct)
    {
        var (from, to) = Resolve(range);
        var booked = await Scoped(from, to)
            .Where(b => Realized.Contains(b.Status))
            .GroupBy(b => b.ResourceId)
            .Select(g => new { ResourceId = g.Key, Count = g.Count(), Minutes = g.Sum(b => b.DurationMinutes), Revenue = g.Sum(b => b.AmountMinor) })
            .ToDictionaryAsync(x => x.ResourceId, ct);

        var available = await AvailableMinutesByResource(from, to, ct);
        var ids = available.Keys.ToList();
        var names = await db.Resources.AsNoTracking().Where(r => ids.Contains(r.Id))
            .Select(r => new { r.Id, r.Name, Location = r.Location.Name, City = r.Location.City.Name })
            .ToListAsync(ct);

        return names.Select(n =>
            {
                var b = booked.GetValueOrDefault(n.Id);
                var bookedHours = (b?.Minutes ?? 0) / 60.0;
                var availableHours = available[n.Id] / 60.0;
                return new ResourceUtilizationDto(n.Id, n.Name, n.Location, n.City, b?.Count ?? 0, Math.Round(bookedHours, 1),
                    Math.Round(availableHours, 1), availableHours > 0 ? Math.Round(100 * bookedHours / availableHours, 1) : 0, b?.Revenue ?? 0);
            })
            .OrderByDescending(x => x.UtilizationPercent)
            .ToList();
    }

    public async Task<List<CityStatsDto>> ByCityAsync(AnalyticsRange range, CancellationToken ct)
    {
        var resources = await ResourceUtilizationAsync(range, ct);
        return resources.GroupBy(r => r.CityName)
            .Select(g =>
            {
                var available = g.Sum(x => x.AvailableHours);
                var booked = g.Sum(x => x.BookedHours);
                return new CityStatsDto(g.Key, g.Sum(x => x.Bookings), g.Sum(x => x.RevenueMinor), Math.Round(booked, 1),
                    available > 0 ? Math.Round(100 * booked / available, 1) : 0);
            })
            .OrderByDescending(c => c.RevenueMinor)
            .ToList();
    }

    private (DateTime From, DateTime To) Resolve(AnalyticsRange range)
    {
        var to = range.ToUtc is { } t ? Clock.AsUtc(t) : clock.UtcNow().Date.AddDays(1);
        var from = range.FromUtc is { } f ? Clock.AsUtc(f) : to.AddDays(-30);
        if (to <= from || to - from > TimeSpan.FromDays(366)) throw new DomainException("Range must be between 1 and 366 days.");
        return (from, to);
    }

    // Admin sees the whole platform, a Host sees only their buildings.
    private IQueryable<Booking> Scoped(DateTime from, DateTime to)
    {
        var q = db.Bookings.AsNoTracking().Where(b => b.StartUtc >= from && b.StartUtc < to);
        if (!currentUser.ManagesAllSpaces())
        {
            var id = currentUser.RequireId();
            q = q.Where(b => b.Resource.Location.HostId == id);
        }
        return q;
    }

    // Opening hours are small (≤ 7 rules per resource), so we load them and do the calendar math in C#.
    private async Task<Dictionary<int, double>> AvailableMinutesByResource(DateTime from, DateTime to, CancellationToken ct)
    {
        var q = db.Resources.AsNoTracking().Where(r => r.IsActive);
        if (!currentUser.ManagesAllSpaces())
        {
            var id = currentUser.RequireId();
            q = q.Where(r => r.Location.HostId == id);
        }
        var rules = await q.Select(r => new { r.Id, Rules = r.AvailabilityRules.Select(a => new { a.DayOfWeek, a.OpenTime, a.CloseTime }).ToList() })
            .ToListAsync(ct);

        var dayCounts = new int[7];
        for (var d = from.Date; d < to; d = d.AddDays(1)) dayCounts[(int)d.DayOfWeek]++;

        return rules.ToDictionary(r => r.Id,
            r => r.Rules.Sum(a => (a.CloseTime - a.OpenTime).TotalMinutes * dayCounts[(int)a.DayOfWeek]));
    }
}
