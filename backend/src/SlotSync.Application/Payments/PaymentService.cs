using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SlotSync.Application.Common;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Enums;
using SlotSync.Domain.Exceptions;

namespace SlotSync.Application.Payments;

// TestOutcome only exists because the gateway is simulated: "success" (default) or "decline".
public record PayRequest(string? TestOutcome);

public record PaymentDto(Guid Id, Guid BookingId, long AmountMinor, string Currency, PaymentStatus Status,
    string Provider, string? ProviderReference, string? FailureReason, long RefundedAmountMinor, DateTime CreatedAtUtc);

public class PaymentService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock, IPaymentGateway gateway, ILogger<PaymentService> logger)
{
    /// <summary>
    /// Idempotent checkout: the client sends an Idempotency-Key header. If the network drops and the
    /// client retries with the same key, we return the first result instead of charging twice.
    /// </summary>
    public async Task<PaymentDto> PayAsync(Guid bookingId, PayRequest request, string idempotencyKey, CancellationToken ct)
    {
        var userId = currentUser.RequireId();
        var existing = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.IdempotencyKey == idempotencyKey, ct);
        if (existing is not null)
        {
            if (existing.BookingId != bookingId) throw new ConflictException("Idempotency key already used for another booking.");
            return ToDto(existing);
        }

        var now = clock.UtcNow();
        var booking = await db.Bookings.Include(b => b.Payments).FirstOrDefaultAsync(b => b.Id == bookingId && b.UserId == userId, ct)
                      ?? throw new NotFoundException(nameof(Booking), bookingId);
        if (booking.Status == BookingStatus.Confirmed) throw new ConflictException("This booking is already paid.");
        if (booking.Status != BookingStatus.Pending || booking.HoldExpiresUtc <= now)
            throw new ConflictException("The reservation hold has expired. Please book again.");

        var payment = new Payment
        {
            BookingId = booking.Id,
            AmountMinor = booking.AmountMinor,
            Currency = booking.Currency,
            Provider = gateway.Name,
            IdempotencyKey = idempotencyKey,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        db.Payments.Add(payment);
        try
        {
            // Record the attempt before calling the outside world. Unique indexes (IdempotencyKey, and
            // "one non-failed payment per booking") make two parallel requests unable to both charge.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var winner = await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.IdempotencyKey == idempotencyKey, ct);
            if (winner is not null && winner.BookingId == bookingId) return ToDto(winner);
            throw new ConflictException("A payment for this booking is already in progress.");
        }

        var result = await gateway.ChargeAsync(
            new ChargeRequest(payment.Id, payment.AmountMinor, payment.Currency, idempotencyKey, request.TestOutcome), ct);

        payment.UpdatedAtUtc = clock.UtcNow();
        payment.ProviderReference = result.Reference;
        if (result.Success)
        {
            payment.Status = PaymentStatus.Succeeded;
            booking.Status = BookingStatus.Confirmed;
            booking.HoldExpiresUtc = null;
            booking.UpdatedAtUtc = payment.UpdatedAtUtc;
            db.CalendarSyncJobs.Add(new CalendarSyncJob
                { BookingId = booking.Id, Operation = CalendarSyncOperation.Create, NextAttemptUtc = now, CreatedAtUtc = now });
            db.Audit(userId, "payment.succeeded", nameof(Payment), payment.Id, now, $"booking={booking.Id}");
        }
        else
        {
            payment.Status = PaymentStatus.Failed;
            payment.FailureReason = result.Error;
            db.Audit(userId, "payment.failed", nameof(Payment), payment.Id, now, result.Error);
            logger.LogWarning("Payment {PaymentId} for booking {BookingId} failed: {Reason}", payment.Id, booking.Id, result.Error);
        }
        await db.SaveChangesAsync(ct);
        return ToDto(payment);
    }

    public async Task<List<PaymentDto>> ForBookingAsync(Guid bookingId, CancellationToken ct)
    {
        var userId = currentUser.RequireId();
        var allowed = await db.Bookings.AnyAsync(b => b.Id == bookingId &&
            (b.UserId == userId || currentUser.Role == UserRole.Admin || b.Resource.Location.HostId == userId), ct);
        if (!allowed) throw new NotFoundException(nameof(Booking), bookingId);
        var list = await db.Payments.AsNoTracking().Where(p => p.BookingId == bookingId).OrderBy(p => p.CreatedAtUtc).ToListAsync(ct);
        return list.Select(ToDto).ToList();
    }

    // Called by BookingService.CancelAsync; the caller saves changes.
    public async Task RefundAsync(Payment payment, long amountMinor, DateTime now, CancellationToken ct)
    {
        var result = await gateway.RefundAsync(payment.ProviderReference!, amountMinor, $"refund-{payment.Id}", ct);
        if (!result.Success)
        {
            logger.LogError("Refund for payment {PaymentId} failed: {Reason}", payment.Id, result.Error);
            throw new ConflictException("Refund could not be processed. Please try again.");
        }
        payment.Status = PaymentStatus.Refunded;
        payment.RefundedAmountMinor = amountMinor;
        payment.UpdatedAtUtc = now;
    }

    private static PaymentDto ToDto(Payment p) => new(p.Id, p.BookingId, p.AmountMinor, p.Currency, p.Status,
        p.Provider, p.ProviderReference, p.FailureReason, p.RefundedAmountMinor, p.CreatedAtUtc);
}
