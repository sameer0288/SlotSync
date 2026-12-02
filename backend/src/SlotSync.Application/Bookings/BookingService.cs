using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Application.Payments;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Enums;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Rules;

namespace SlotSync.Application.Bookings;

public record CreateBookingRequest(
    [Range(1, int.MaxValue)] int ResourceId,
    DateTime StartUtc,
    DateTime EndUtc,
    [Range(1, 500)] int Attendees,
    [StringLength(500)] string? Purpose);

public record UpdateBookingRequest(DateTime StartUtc, DateTime EndUtc, [Range(1, 500)] int Attendees, [StringLength(500)] string? Purpose);

public record BookingQuery(string? Scope = null, BookingStatus? Status = null, int? ResourceId = null,
    DateTime? FromUtc = null, DateTime? ToUtc = null, int Page = 1, int PageSize = 20);

public record BookingDto(Guid Id, int ResourceId, string ResourceName, string Category, string LocationName, string Address,
    string CityName, string TimeZoneId, Guid UserId, string UserName, DateTime StartUtc, DateTime EndUtc, int DurationMinutes,
    int Attendees, string? Purpose, BookingStatus Status, long AmountMinor, string Currency, DateTime? HoldExpiresUtc,
    int FreeCancellationHours, PaymentStatus? PaymentStatus, long RefundedAmountMinor, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);

public class BookingService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock, PaymentService payments)
{
    private const int MaxAttempts = 3;

    /// <summary>
    /// Double-booking prevention (optimistic concurrency on the Resource row):
    ///  1. Load the resource, including its BookingVersion token.
    ///  2. Check for overlapping active bookings (SQL query).
    ///  3. Insert the booking AND set Resource.BookingVersion = new Guid in ONE SaveChanges (one transaction).
    ///     EF's UPDATE has "WHERE Id = @id AND BookingVersion = @old".
    ///  4. If another request booked the same resource between 1 and 3, that UPDATE matches 0 rows,
    ///     EF throws DbUpdateConcurrencyException, the whole transaction rolls back, and we retry from step 1.
    ///     The retry sees the other booking: if it overlaps we return 409, otherwise we succeed.
    /// </summary>
    public async Task<BookingDto> CreateAsync(CreateBookingRequest request, CancellationToken ct)
    {
        var userId = currentUser.RequireId();
        var range = new TimeRange(Clock.AsUtc(request.StartUtc), Clock.AsUtc(request.EndUtc));

        for (var attempt = 1; ; attempt++)
        {
            var now = clock.UtcNow();
            var resource = await LoadForBooking(request.ResourceId, ct);
            BookingRules.Validate(resource, range, request.Attendees, now, Clock.Zone(resource.Location.City.TimeZoneId));
            await EnsureNoOverlap(resource, range, now, excludeBookingId: null, ct);

            var booking = new Booking
            {
                ResourceId = resource.Id,
                UserId = userId,
                StartUtc = range.Start,
                EndUtc = range.End,
                DurationMinutes = range.Minutes,
                Attendees = request.Attendees,
                Purpose = request.Purpose?.Trim(),
                Status = BookingStatus.Pending,
                AmountMinor = BookingRules.CalculatePrice(resource.HourlyRateMinor, range.Minutes),
                Currency = resource.Currency,
                HoldExpiresUtc = now + BookingRules.PaymentHold,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            };
            db.Bookings.Add(booking);
            resource.BookingVersion = Guid.NewGuid();
            db.Audit(userId, "booking.created", nameof(Booking), booking.Id, now, $"resource={resource.Id}");

            try
            {
                await db.SaveChangesAsync(ct);
                return await GetAsync(booking.Id, ct);
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
            {
                db.ChangeTracker.Clear(); // forget the failed attempt and re-read fresh data
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new ConflictException("This space is being booked by someone else right now. Please try again.");
            }
        }
    }

    public async Task<BookingDto> GetAsync(Guid id, CancellationToken ct)
    {
        var dto = await db.Bookings.AsNoTracking().Where(b => b.Id == id).Select(Projection).FirstOrDefaultAsync(ct)
                  ?? throw new NotFoundException(nameof(Booking), id);
        if (dto.UserId != currentUser.UserId && !currentUser.ManagesAllSpaces())
        {
            var hostId = await db.Resources.Where(r => r.Id == dto.ResourceId).Select(r => r.Location.HostId).FirstAsync(ct);
            if (hostId != currentUser.UserId) throw new NotFoundException(nameof(Booking), id); // 404, not 403: don't leak existence
        }
        return dto;
    }

    public Task<PagedResult<BookingDto>> MineAsync(BookingQuery q, CancellationToken ct)
    {
        var userId = currentUser.RequireId();
        var now = clock.UtcNow();
        var query = db.Bookings.AsNoTracking().Where(b => b.UserId == userId);
        query = q.Scope switch
        {
            "upcoming" => query.Where(b => b.EndUtc > now && (b.Status == BookingStatus.Confirmed
                              || (b.Status == BookingStatus.Pending && b.HoldExpiresUtc > now))).OrderBy(b => b.StartUtc),
            "past" => query.Where(b => b.EndUtc <= now || b.Status == BookingStatus.Cancelled
                              || (b.Status == BookingStatus.Pending && b.HoldExpiresUtc <= now)).OrderByDescending(b => b.StartUtc),
            _ => query.OrderByDescending(b => b.StartUtc),
        };
        if (q.Status is not null) query = query.Where(b => b.Status == q.Status);
        return query.Select(Projection).ToPagedAsync(q.Page, q.PageSize, ct);
    }

    // Admin: every booking. Host: bookings at their buildings.
    public Task<PagedResult<BookingDto>> ListAsync(BookingQuery q, CancellationToken ct)
    {
        var userId = currentUser.RequireId();
        var query = db.Bookings.AsNoTracking();
        if (!currentUser.ManagesAllSpaces()) query = query.Where(b => b.Resource.Location.HostId == userId);
        if (q.Status is not null) query = query.Where(b => b.Status == q.Status);
        if (q.ResourceId is not null) query = query.Where(b => b.ResourceId == q.ResourceId);
        if (q.FromUtc is not null) { var from = Clock.AsUtc(q.FromUtc.Value); query = query.Where(b => b.StartUtc >= from); }
        if (q.ToUtc is not null) { var to = Clock.AsUtc(q.ToUtc.Value); query = query.Where(b => b.StartUtc < to); }
        return query.OrderByDescending(b => b.StartUtc).Select(Projection).ToPagedAsync(q.Page, q.PageSize, ct);
    }

    // Reschedule / edit. Duration must stay the same so the amount already paid stays correct.
    public async Task<BookingDto> UpdateAsync(Guid id, UpdateBookingRequest request, CancellationToken ct)
    {
        var range = new TimeRange(Clock.AsUtc(request.StartUtc), Clock.AsUtc(request.EndUtc));
        for (var attempt = 1; ; attempt++)
        {
            var now = clock.UtcNow();
            var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException(nameof(Booking), id);
            if (booking.UserId != currentUser.UserId) throw new NotFoundException(nameof(Booking), id);
            if (booking.Status is not (BookingStatus.Pending or BookingStatus.Confirmed) || booking.StartUtc <= now)
                throw new DomainException("Only upcoming bookings can be changed.");
            if (range.Minutes != booking.DurationMinutes)
                throw new DomainException("To change the duration, cancel and book again.");

            var resource = await LoadForBooking(booking.ResourceId, ct);
            BookingRules.Validate(resource, range, request.Attendees, now, Clock.Zone(resource.Location.City.TimeZoneId));
            var timeChanged = range.Start != booking.StartUtc;
            if (timeChanged)
            {
                await EnsureNoOverlap(resource, range, now, booking.Id, ct);
                resource.BookingVersion = Guid.NewGuid();
                booking.StartUtc = range.Start;
                booking.EndUtc = range.End;
                if (booking.Status == BookingStatus.Confirmed) EnqueueCalendar(booking.Id, CalendarSyncOperation.Update, now);
            }
            booking.Attendees = request.Attendees;
            booking.Purpose = request.Purpose?.Trim();
            booking.UpdatedAtUtc = now;
            db.Audit(currentUser.UserId, "booking.updated", nameof(Booking), id, now, timeChanged ? "rescheduled" : null);

            try
            {
                await db.SaveChangesAsync(ct);
                return await GetAsync(id, ct);
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
            {
                db.ChangeTracker.Clear();
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new ConflictException("This space was just booked by someone else. Please pick another time.");
            }
        }
    }

    public async Task<BookingDto> CancelAsync(Guid id, CancellationToken ct)
    {
        var now = clock.UtcNow();
        var booking = await db.Bookings.Include(b => b.Resource).ThenInclude(r => r.Location)
                          .Include(b => b.Payments)
                          .FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException(nameof(Booking), id);

        var isOwner = booking.UserId == currentUser.UserId;
        var isManager = currentUser.ManagesAllSpaces() || booking.Resource.Location.HostId == currentUser.UserId;
        if (!isOwner && !isManager) throw new NotFoundException(nameof(Booking), id);
        if (booking.Status is not (BookingStatus.Pending or BookingStatus.Confirmed) || booking.StartUtc <= now)
            throw new DomainException("Only upcoming bookings can be cancelled.");

        var wasConfirmed = booking.Status == BookingStatus.Confirmed;
        booking.Status = BookingStatus.Cancelled;
        booking.HoldExpiresUtc = null;
        booking.UpdatedAtUtc = now;

        // Host/admin cancelling = always full refund. Member cancelling = refund per policy.
        var paid = booking.Payments.FirstOrDefault(p => p.Status == PaymentStatus.Succeeded);
        if (paid is not null)
        {
            var refund = isManager && !isOwner
                ? paid.AmountMinor
                : BookingRules.RefundAmount(paid.AmountMinor, booking.StartUtc, now, booking.Resource.Policy.FreeCancellationHours);
            if (refund > 0) await payments.RefundAsync(paid, refund, now, ct);
        }
        if (wasConfirmed) EnqueueCalendar(booking.Id, CalendarSyncOperation.Delete, now);

        db.Audit(currentUser.UserId, "booking.cancelled", nameof(Booking), id, now, isOwner ? "by member" : "by host/admin");
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    private async Task<Resource> LoadForBooking(int resourceId, CancellationToken ct) =>
        await db.Resources
            .Include(r => r.Location).ThenInclude(l => l.City)
            .Include(r => r.AvailabilityRules)
            .FirstOrDefaultAsync(r => r.Id == resourceId, ct)
        ?? throw new NotFoundException(nameof(Resource), resourceId);

    // SQL: SELECT CASE WHEN EXISTS (... WHERE ResourceId = @id AND StartUtc < @end AND EndUtc > @start AND <active>) ...
    // Uses index IX_Bookings_ResourceId_StartUtc. The buffer is applied to the parameters, not the columns,
    // so SQL Server can still seek the index.
    private async Task EnsureNoOverlap(Resource resource, TimeRange range, DateTime now, Guid? excludeBookingId, CancellationToken ct)
    {
        var buffer = TimeSpan.FromMinutes(resource.Policy.BufferMinutes);
        var windowStart = range.Start - buffer;
        var windowEnd = range.End + buffer;

        var overlaps = await db.Bookings.AnyAsync(b =>
            b.ResourceId == resource.Id
            && b.Id != excludeBookingId
            && b.StartUtc < windowEnd
            && b.EndUtc > windowStart
            && (b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Completed
                || (b.Status == BookingStatus.Pending && b.HoldExpiresUtc > now)), ct);

        if (overlaps)
            throw new ConflictException(resource.Policy.BufferMinutes > 0
                ? $"This time overlaps an existing booking (including the {resource.Policy.BufferMinutes}-minute buffer)."
                : "This time overlaps an existing booking.");
    }

    internal void EnqueueCalendar(Guid bookingId, CalendarSyncOperation op, DateTime now) =>
        db.CalendarSyncJobs.Add(new CalendarSyncJob { BookingId = bookingId, Operation = op, NextAttemptUtc = now, CreatedAtUtc = now });

    internal static readonly Expression<Func<Booking, BookingDto>> Projection = b => new BookingDto(
        b.Id, b.ResourceId, b.Resource.Name, b.Resource.Category.Name, b.Resource.Location.Name, b.Resource.Location.Address,
        b.Resource.Location.City.Name, b.Resource.Location.City.TimeZoneId, b.UserId, b.User.FullName,
        b.StartUtc, b.EndUtc, b.DurationMinutes, b.Attendees, b.Purpose, b.Status, b.AmountMinor, b.Currency, b.HoldExpiresUtc,
        b.Resource.Policy.FreeCancellationHours,
        b.Payments.OrderByDescending(p => p.CreatedAtUtc).Select(p => (PaymentStatus?)p.Status).FirstOrDefault(),
        b.Payments.Sum(p => p.RefundedAmountMinor),
        b.CreatedAtUtc, b.UpdatedAtUtc);
}
