using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SlotSync.Application.Bookings;
using SlotSync.Application.Common;
using SlotSync.Application.Payments;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Enums;
using SlotSync.Domain.Exceptions;
using SlotSync.Infrastructure.Persistence;

namespace SlotSync.UnitTests;

internal class FixedClock(DateTime utcNow) : TimeProvider
{
    public DateTime Now { get; set; } = utcNow;
    public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
}

internal class TestUser(Guid id, params string[] permissions) : ICurrentUser
{
    public Guid? UserId { get; set; } = id;
    public HashSet<string> Permissions { get; } = [.. permissions];
    public bool Has(string permission) => Permissions.Contains(permission);
    public List<int> Warehouses { get; } = [];
    public IReadOnlyCollection<int> AssignedWarehouseIds => Warehouses;
}

/// <summary>
/// Service-level tests: real EF Core against in-memory SQLite (fast, no server), with the payment
/// gateway mocked by Moq so we can control and verify calls to the outside world.
/// </summary>
public sealed class BookingServiceTests : IDisposable
{
    private static readonly TimeZoneInfo Ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly AppDbContext _db;
    private readonly FixedClock _clock = new(new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc)); // Mon 05:30 IST
    private readonly TestUser _user;
    private readonly Mock<IPaymentGateway> _gateway = new();
    private readonly BookingService _bookings;
    private readonly PaymentService _payments;
    private readonly Resource _room;

    public BookingServiceTests()
    {
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();

        var host = new User { FullName = "Host", Email = "h@x.dev", Role = UserRole.Host };
        var member = new User { FullName = "Member", Email = "m@x.dev" };
        _room = new Resource
        {
            Name = "Room A", Capacity = 6, HourlyRateMinor = 100_000,
            Category = new ResourceCategory { Name = "Meeting Room" },
            Location = new Location { Name = "HQ", Address = "1 Main St", Host = host, City = new City { Name = "Pune", Country = "India" } },
            Policy = new BookingPolicy { BufferMinutes = 15, FreeCancellationHours = 24 },
            AvailabilityRules = Enum.GetValues<DayOfWeek>()
                .Select(d => new AvailabilityRule { DayOfWeek = d, OpenTime = new(8, 0), CloseTime = new(20, 0) }).ToList(),
        };
        _db.AddRange(host, member, _room);
        _db.SaveChanges();

        _user = new TestUser(member.Id, SlotSync.Domain.Access.Permissions.WorkspaceBook);
        _gateway.SetupGet(g => g.Name).Returns("mock");
        _gateway.Setup(g => g.ChargeAsync(It.IsAny<ChargeRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChargeRequest r, CancellationToken _) =>
                r.TestOutcome == "decline" ? new GatewayResult(false, "ch_1", "declined") : new GatewayResult(true, "ch_1", null));
        _gateway.Setup(g => g.RefundAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GatewayResult(true, "rf_1", null));

        _payments = new PaymentService(_db, _user, _clock, _gateway.Object, NullLogger<PaymentService>.Instance);
        _bookings = new BookingService(_db, _user, _clock, _payments);
    }

    private CreateBookingRequest Request(int fromHour, int fromMin, int toHour, int toMin, int day = 8) => new(_room.Id,
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 12, day, fromHour, fromMin, 0), Ist),
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 12, day, toHour, toMin, 0), Ist), 4, "Planning");

    [Fact]
    public async Task Create_holds_the_slot_as_pending_with_calculated_price()
    {
        var b = await _bookings.CreateAsync(Request(10, 0, 11, 30), default);

        Assert.Equal(BookingStatus.Pending, b.Status);
        Assert.Equal(150_000, b.AmountMinor); // ₹1000/h × 1.5h
        Assert.Equal(_clock.Now.AddMinutes(15), b.HoldExpiresUtc);
    }

    [Fact]
    public async Task Overlapping_booking_is_rejected_with_conflict()
    {
        await _bookings.CreateAsync(Request(10, 0, 11, 0), default);
        await Assert.ThrowsAsync<ConflictException>(() => _bookings.CreateAsync(Request(10, 30, 11, 30), default));
    }

    [Fact]
    public async Task Booking_inside_buffer_is_rejected_but_after_buffer_is_allowed()
    {
        await _bookings.CreateAsync(Request(10, 0, 11, 0), default);
        await Assert.ThrowsAsync<ConflictException>(() => _bookings.CreateAsync(Request(11, 0, 12, 0), default));
        var ok = await _bookings.CreateAsync(Request(11, 15, 12, 15), default);
        Assert.Equal(BookingStatus.Pending, ok.Status);
    }

    [Fact]
    public async Task Expired_unpaid_hold_no_longer_blocks_the_slot()
    {
        await _bookings.CreateAsync(Request(10, 0, 11, 0), default);
        _clock.Now = _clock.Now.AddMinutes(16);
        var second = await _bookings.CreateAsync(Request(10, 0, 11, 0), default);
        Assert.Equal(BookingStatus.Pending, second.Status);
    }

    [Fact]
    public async Task Successful_payment_confirms_booking_and_queues_calendar_sync()
    {
        var b = await _bookings.CreateAsync(Request(10, 0, 11, 0), default);
        var p = await _payments.PayAsync(b.Id, new PayRequest(null), "key-1", default);

        Assert.Equal(PaymentStatus.Succeeded, p.Status);
        Assert.Equal(BookingStatus.Confirmed, (await _bookings.GetAsync(b.Id, default)).Status);
        Assert.Equal(1, await _db.CalendarSyncJobs.CountAsync(j => j.BookingId == b.Id && j.Operation == CalendarSyncOperation.Create));
    }

    [Fact]
    public async Task Declined_payment_leaves_booking_pending()
    {
        var b = await _bookings.CreateAsync(Request(10, 0, 11, 0), default);
        var p = await _payments.PayAsync(b.Id, new PayRequest("decline"), "key-1", default);

        Assert.Equal(PaymentStatus.Failed, p.Status);
        Assert.Equal(BookingStatus.Pending, (await _bookings.GetAsync(b.Id, default)).Status);
    }

    [Fact] // Retrying with the same Idempotency-Key must not charge twice.
    public async Task Paying_twice_with_same_key_charges_once()
    {
        var b = await _bookings.CreateAsync(Request(10, 0, 11, 0), default);
        var first = await _payments.PayAsync(b.Id, new PayRequest(null), "same-key", default);
        var second = await _payments.PayAsync(b.Id, new PayRequest(null), "same-key", default);

        Assert.Equal(first.Id, second.Id);
        _gateway.Verify(g => g.ChargeAsync(It.IsAny<ChargeRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Cancelling_early_refunds_in_full()
    {
        var b = await _bookings.CreateAsync(Request(10, 0, 11, 0, day: 10), default); // 3 days ahead
        await _payments.PayAsync(b.Id, new PayRequest(null), "k", default);

        var cancelled = await _bookings.CancelAsync(b.Id, default);

        Assert.Equal(BookingStatus.Cancelled, cancelled.Status);
        Assert.Equal(100_000, cancelled.RefundedAmountMinor);
        _gateway.Verify(g => g.RefundAsync("ch_1", 100_000, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Cancelling_late_gives_no_refund()
    {
        var b = await _bookings.CreateAsync(Request(10, 0, 11, 0), default); // Tue 10:00 IST
        await _payments.PayAsync(b.Id, new PayRequest(null), "k", default);
        _clock.Now = _clock.Now.AddHours(12); // Mon 17:30 IST: only 16.5h before start, inside the 24h window

        var cancelled = await _bookings.CancelAsync(b.Id, default);

        Assert.Equal(0, cancelled.RefundedAmountMinor);
        _gateway.Verify(g => g.RefundAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Other_members_cannot_see_or_cancel_my_booking()
    {
        var b = await _bookings.CreateAsync(Request(10, 0, 11, 0), default);
        _user.UserId = Guid.NewGuid();
        await Assert.ThrowsAsync<NotFoundException>(() => _bookings.GetAsync(b.Id, default));
        await Assert.ThrowsAsync<NotFoundException>(() => _bookings.CancelAsync(b.Id, default));
    }

    [Fact]
    public async Task Reschedule_must_keep_duration()
    {
        var b = await _bookings.CreateAsync(Request(10, 0, 11, 0), default);
        var longer = Request(12, 0, 14, 0);
        await Assert.ThrowsAsync<DomainException>(() =>
            _bookings.UpdateAsync(b.Id, new UpdateBookingRequest(longer.StartUtc, longer.EndUtc, 2, null), default));
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }
}
