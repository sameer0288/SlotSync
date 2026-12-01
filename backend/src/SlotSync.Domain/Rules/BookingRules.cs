using SlotSync.Domain.Entities;
using SlotSync.Domain.Exceptions;

namespace SlotSync.Domain.Rules;

// Half-open interval [Start, End): a booking ending at 11:00 does not overlap one starting at 11:00.
public readonly record struct TimeRange(DateTime Start, DateTime End)
{
    public bool Overlaps(TimeRange other) => Start < other.End && other.Start < End;
    public int Minutes => (int)(End - Start).TotalMinutes;
}

public static class BookingRules
{
    public const int SlotGranularityMinutes = 15;
    public static readonly TimeSpan PaymentHold = TimeSpan.FromMinutes(15);

    // Two bookings conflict if they overlap once the buffer is added after each one.
    // A 10:00-11:00 booking with a 15 min buffer blocks [09:45, 11:15) for new bookings.
    public static bool Conflicts(TimeRange existing, TimeRange requested, int bufferMinutes)
    {
        var buffer = TimeSpan.FromMinutes(bufferMinutes);
        return requested.Start < existing.End + buffer && existing.Start < requested.End + buffer;
    }

    // Rounds up to the next paisa so the platform never under-charges.
    public static long CalculatePrice(long hourlyRateMinor, int minutes) =>
        (hourlyRateMinor * minutes + 59) / 60;

    // Full refund when cancelled at least FreeCancellationHours before start, otherwise none.
    public static long RefundAmount(long paidMinor, DateTime startUtc, DateTime nowUtc, int freeCancellationHours) =>
        nowUtc <= startUtc.AddHours(-freeCancellationHours) ? paidMinor : 0;

    // Validates everything that can be checked without looking at other bookings.
    public static void Validate(Resource resource, TimeRange range, int attendees, DateTime nowUtc, TimeZoneInfo zone)
    {
        if (!resource.IsActive || !resource.Location.IsActive)
            throw new DomainException("This space is not accepting bookings.");
        if (range.End <= range.Start)
            throw new DomainException("End time must be after start time.");
        if (range.Start <= nowUtc)
            throw new DomainException("Bookings must start in the future.");
        if (range.Start.Minute % SlotGranularityMinutes != 0 || range.End.Minute % SlotGranularityMinutes != 0
            || range.Start.Second != 0 || range.End.Second != 0)
            throw new DomainException($"Times must be on {SlotGranularityMinutes}-minute boundaries.");
        if (attendees < 1 || attendees > resource.Capacity)
            throw new DomainException($"Attendees must be between 1 and {resource.Capacity}.");

        var p = resource.Policy;
        if (range.Minutes < p.MinDurationMinutes || range.Minutes > p.MaxDurationMinutes)
            throw new DomainException($"Duration must be between {p.MinDurationMinutes} and {p.MaxDurationMinutes} minutes.");
        if (range.Start > nowUtc.AddDays(p.MaxAdvanceDays))
            throw new DomainException($"Bookings can be made at most {p.MaxAdvanceDays} days in advance.");
        if (!IsWithinOperatingHours(resource.AvailabilityRules, range, zone))
            throw new DomainException("The requested time is outside this space's operating hours.");
    }

    public static bool IsWithinOperatingHours(IEnumerable<AvailabilityRule> rules, TimeRange range, TimeZoneInfo zone)
    {
        var start = TimeZoneInfo.ConvertTimeFromUtc(range.Start, zone);
        var end = TimeZoneInfo.ConvertTimeFromUtc(range.End, zone);
        if (start.Date != end.Date && end.TimeOfDay != TimeSpan.Zero) return false;

        var startTime = TimeOnly.FromDateTime(start);
        var endTime = end.TimeOfDay == TimeSpan.Zero && end.Date > start.Date ? TimeOnly.MaxValue : TimeOnly.FromDateTime(end);
        return rules.Any(r => r.DayOfWeek == start.DayOfWeek && r.OpenTime <= startTime && endTime <= r.CloseTime);
    }
}
