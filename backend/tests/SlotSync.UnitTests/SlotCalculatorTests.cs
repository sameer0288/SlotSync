using SlotSync.Domain.Entities;
using SlotSync.Domain.Rules;

namespace SlotSync.UnitTests;

public class SlotCalculatorTests
{
    private static readonly DateTime D = new(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);
    private static TimeRange R(double fromHour, double toHour) => new(D.AddHours(fromHour), D.AddHours(toHour));

    [Fact] // 08:00 IST is 02:30 UTC: operating hours are local to the building's city.
    public void Open_windows_are_converted_from_local_time_to_utc()
    {
        var ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
        var rules = new[] { new AvailabilityRule { DayOfWeek = DayOfWeek.Tuesday, OpenTime = new(8, 0), CloseTime = new(20, 0) } };

        var open = SlotCalculator.OpenWindows(rules, new DateOnly(2026, 12, 8), ist);

        Assert.Equal([R(2.5, 14.5)], open);
    }

    [Fact]
    public void Closed_day_has_no_windows()
    {
        var rules = new[] { new AvailabilityRule { DayOfWeek = DayOfWeek.Monday, OpenTime = new(8, 0), CloseTime = new(20, 0) } };
        Assert.Empty(SlotCalculator.OpenWindows(rules, new DateOnly(2026, 12, 8), TimeZoneInfo.Utc));
    }

    [Fact] // Open 9-17, booked 10-11 and 13-14 with 15-min buffer -> free 9-9:45, 11:15-12:45, 14:15-17.
    public void Free_windows_subtract_bookings_widened_by_buffer()
    {
        var free = SlotCalculator.FreeWindows([R(9, 17)], [R(10, 11), R(13, 14)], 15);
        Assert.Equal([R(9, 9.75), R(11.25, 12.75), R(14.25, 17)], free);
    }

    [Fact]
    public void Overlapping_busy_ranges_are_merged()
    {
        var merged = SlotCalculator.Merge([R(10, 11), R(10.5, 12), R(14, 15), R(12, 13)]);
        Assert.Equal([R(10, 13), R(14, 15)], merged);
    }

    [Fact]
    public void Fully_booked_day_has_no_free_windows() =>
        Assert.Empty(SlotCalculator.FreeWindows([R(9, 17)], [R(8, 18)], 0));

    [Fact] // 1h slots on a 30-min grid inside 9:00-11:00 -> 9:00, 9:30, 10:00.
    public void Slots_fit_duration_on_step_grid()
    {
        var slots = SlotCalculator.Slots([R(9, 11)], 60, 30, DateTime.MinValue);
        Assert.Equal([R(9, 10), R(9.5, 10.5), R(10, 11)], slots);
    }

    [Fact] // A free window starting at 9:10 is aligned up to 9:30; nothing before "notBefore".
    public void Slots_are_aligned_and_never_in_the_past()
    {
        var slots = SlotCalculator.Slots([R(9 + 10 / 60.0, 12)], 60, 30, D.AddHours(10));
        Assert.Equal(D.AddHours(10), slots[0].Start);
        Assert.All(slots, s => Assert.True(s.End <= D.AddHours(12)));
    }

    [Fact]
    public void Window_shorter_than_duration_yields_no_slots() =>
        Assert.Empty(SlotCalculator.Slots([R(9, 9.5)], 60, 30, DateTime.MinValue));
}
