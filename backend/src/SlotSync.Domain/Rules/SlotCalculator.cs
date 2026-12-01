using SlotSync.Domain.Entities;

namespace SlotSync.Domain.Rules;

/// <summary>
/// Pure interval math for the slot finder. No database, no clock: easy to unit test.
///   1. Open windows  = operating hours for that local date, converted to UTC.
///   2. Busy windows  = existing bookings, each widened by the buffer on both sides.
///   3. Free windows  = open windows minus merged busy windows.
///   4. Slots         = every start (on a step grid) where start + duration fits in a free window.
/// </summary>
public static class SlotCalculator
{
    public static List<TimeRange> OpenWindows(IEnumerable<AvailabilityRule> rules, DateOnly localDate, TimeZoneInfo zone)
    {
        return rules
            .Where(r => r.DayOfWeek == localDate.DayOfWeek)
            .Select(r => new TimeRange(
                ToUtc(localDate.ToDateTime(r.OpenTime), zone),
                r.CloseTime == TimeOnly.MaxValue
                    ? ToUtc(localDate.AddDays(1).ToDateTime(TimeOnly.MinValue), zone)
                    : ToUtc(localDate.ToDateTime(r.CloseTime), zone)))
            .Where(w => w.End > w.Start)
            .OrderBy(w => w.Start)
            .ToList();
    }

    public static List<TimeRange> FreeWindows(IEnumerable<TimeRange> open, IEnumerable<TimeRange> busy, int bufferMinutes)
    {
        var buffer = TimeSpan.FromMinutes(bufferMinutes);
        var blocked = Merge(busy.Select(b => new TimeRange(b.Start - buffer, b.End + buffer)));

        var free = new List<TimeRange>();
        foreach (var window in open)
        {
            var cursor = window.Start;
            foreach (var b in blocked)
            {
                if (b.End <= cursor) continue;      // blocked range entirely before cursor
                if (b.Start >= window.End) break;   // blocked range after this window (sorted)
                if (b.Start > cursor) free.Add(new TimeRange(cursor, b.Start));
                cursor = b.End > cursor ? b.End : cursor;
            }
            if (cursor < window.End) free.Add(new TimeRange(cursor, window.End));
        }
        return free;
    }

    public static List<TimeRange> Slots(IEnumerable<TimeRange> free, int durationMinutes, int stepMinutes, DateTime notBeforeUtc)
    {
        var duration = TimeSpan.FromMinutes(durationMinutes);
        var slots = new List<TimeRange>();
        foreach (var w in free)
        {
            var start = AlignUp(w.Start > notBeforeUtc ? w.Start : notBeforeUtc, stepMinutes);
            for (; start + duration <= w.End; start = start.AddMinutes(stepMinutes))
                slots.Add(new TimeRange(start, start + duration));
        }
        return slots;
    }

    public static List<TimeRange> Merge(IEnumerable<TimeRange> ranges)
    {
        var merged = new List<TimeRange>();
        foreach (var r in ranges.OrderBy(r => r.Start))
        {
            if (merged.Count > 0 && r.Start <= merged[^1].End)
                merged[^1] = merged[^1] with { End = r.End > merged[^1].End ? r.End : merged[^1].End };
            else
                merged.Add(r);
        }
        return merged;
    }

    private static DateTime AlignUp(DateTime t, int stepMinutes)
    {
        var ticks = TimeSpan.FromMinutes(stepMinutes).Ticks;
        var rem = t.Ticks % ticks;
        return rem == 0 ? t : new DateTime(t.Ticks - rem + ticks, DateTimeKind.Utc);
    }

    private static DateTime ToUtc(DateTime local, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone);
}
