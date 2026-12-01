using SlotSync.Domain.Entities;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Rules;

namespace SlotSync.UnitTests;

public class BookingRulesTests
{
    private static readonly DateTime Day = new(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);
    private static TimeRange At(int h1, int m1, int h2, int m2) => new(Day.AddHours(h1).AddMinutes(m1), Day.AddHours(h2).AddMinutes(m2));

    [Fact] // The spec example: 10:00-11:00 and 10:30-11:30 must not both be allowed.
    public void Overlapping_bookings_conflict() =>
        Assert.True(BookingRules.Conflicts(At(10, 0, 11, 0), At(10, 30, 11, 30), bufferMinutes: 0));

    [Fact] // Half-open intervals: back-to-back bookings are fine when there is no buffer.
    public void Back_to_back_bookings_without_buffer_do_not_conflict() =>
        Assert.False(BookingRules.Conflicts(At(10, 0, 11, 0), At(11, 0, 12, 0), bufferMinutes: 0));

    [Theory] // 15-min buffer after 10:00-11:00: next booking may start at 11:15 at the earliest.
    [InlineData(11, 0, true)]
    [InlineData(11, 10, true)]
    [InlineData(11, 15, false)]
    public void Buffer_blocks_time_after_a_booking(int h, int m, bool expectedConflict) =>
        Assert.Equal(expectedConflict, BookingRules.Conflicts(At(10, 0, 11, 0), new TimeRange(Day.AddHours(h).AddMinutes(m), Day.AddHours(h + 1).AddMinutes(m)), 15));

    [Fact] // The buffer also applies BEFORE an existing booking (cleaning/setup time for the next meeting).
    public void Buffer_blocks_time_before_a_booking()
    {
        Assert.True(BookingRules.Conflicts(At(12, 0, 13, 0), At(11, 0, 11, 50), 15));
        Assert.False(BookingRules.Conflicts(At(12, 0, 13, 0), At(11, 0, 11, 45), 15));
    }

    [Theory]
    [InlineData(150000, 90, 225000)] // ₹1500/h for 1.5h = ₹2250
    [InlineData(100, 1, 2)]          // rounds up, never under-charges
    [InlineData(6000, 30, 3000)]
    public void Price_is_prorated_and_rounded_up(long hourly, int minutes, long expected) =>
        Assert.Equal(expected, BookingRules.CalculatePrice(hourly, minutes));

    [Fact]
    public void Full_refund_when_cancelled_before_the_free_cancellation_window()
    {
        var start = Day.AddDays(3);
        Assert.Equal(5000, BookingRules.RefundAmount(5000, start, start.AddHours(-25), 24));
        Assert.Equal(0, BookingRules.RefundAmount(5000, start, start.AddHours(-23), 24));
    }

    // ---- Validate(): capacity, duration, hours, time alignment ----

    private static readonly TimeZoneInfo Ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
    private static readonly DateTime Now = new(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc); // Monday 05:30 IST

    private static Resource Room() => new()
    {
        Capacity = 6,
        Location = new Location { IsActive = true },
        Policy = new BookingPolicy { MinDurationMinutes = 30, MaxDurationMinutes = 240, MaxAdvanceDays = 30 },
        AvailabilityRules = Enum.GetValues<DayOfWeek>()
            .Select(d => new AvailabilityRule { DayOfWeek = d, OpenTime = new TimeOnly(8, 0), CloseTime = new TimeOnly(20, 0) }).ToList(),
    };

    // Tuesday 2026-12-08, IST local time -> UTC.
    private static TimeRange Local(int h1, int m1, int h2, int m2) => new(
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 12, 8, h1, m1, 0), Ist),
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 12, 8, h2, m2, 0), Ist));

    [Fact]
    public void Valid_booking_passes() => BookingRules.Validate(Room(), Local(10, 0, 11, 0), 4, Now, Ist);

    [Fact]
    public void Too_many_attendees_is_rejected() =>
        Assert.Throws<DomainException>(() => BookingRules.Validate(Room(), Local(10, 0, 11, 0), 7, Now, Ist));

    [Fact]
    public void Shorter_than_minimum_duration_is_rejected() =>
        Assert.Throws<DomainException>(() => BookingRules.Validate(Room(), Local(10, 0, 10, 15), 1, Now, Ist));

    [Fact]
    public void Outside_operating_hours_is_rejected() =>
        Assert.Throws<DomainException>(() => BookingRules.Validate(Room(), Local(19, 30, 20, 30), 1, Now, Ist));

    [Fact]
    public void Times_not_on_15_minute_grid_are_rejected() =>
        Assert.Throws<DomainException>(() => BookingRules.Validate(Room(), Local(10, 5, 11, 5), 1, Now, Ist));

    [Fact]
    public void Past_bookings_are_rejected() =>
        Assert.Throws<DomainException>(() => BookingRules.Validate(Room(), Local(10, 0, 11, 0), 1, Now.AddDays(5), Ist));

    [Fact]
    public void Inactive_resource_is_rejected()
    {
        var room = Room();
        room.IsActive = false;
        Assert.Throws<DomainException>(() => BookingRules.Validate(room, Local(10, 0, 11, 0), 1, Now, Ist));
    }
}
