using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SlotSync.Application.Common;

namespace SlotSync.Infrastructure.Integrations;

/// <summary>
/// SIMULATED payment gateway. No money moves. It mimics what Razorpay/Stripe do:
/// returns a provider reference, honours idempotency keys, and can decline on request.
/// A real implementation would call the provider's API (server-side secret key) and confirm
/// the final state via a signed webhook. See docs/INTEGRATIONS.md.
/// </summary>
public class SimulatedPaymentGateway(ILogger<SimulatedPaymentGateway> logger) : IPaymentGateway
{
    private static readonly ConcurrentDictionary<string, GatewayResult> Seen = new();
    public string Name => "simulated";

    public async Task<GatewayResult> ChargeAsync(ChargeRequest request, CancellationToken ct)
    {
        await Task.Delay(250, ct); // pretend network latency
        var result = Seen.GetOrAdd(request.IdempotencyKey, _ => request.TestOutcome == "decline"
            ? new GatewayResult(false, $"sim_ch_{Guid.NewGuid():N}", "Card declined (simulated).")
            : new GatewayResult(true, $"sim_ch_{Guid.NewGuid():N}", null));
        // Log amounts and ids only. Never log card data or tokens.
        logger.LogInformation("Simulated charge {PaymentId} {Amount} {Currency} -> {Success}",
            request.PaymentId, request.AmountMinor, request.Currency, result.Success);
        return result;
    }

    public async Task<GatewayResult> RefundAsync(string providerReference, long amountMinor, string idempotencyKey, CancellationToken ct)
    {
        await Task.Delay(150, ct);
        var result = Seen.GetOrAdd(idempotencyKey, _ => new GatewayResult(true, $"sim_rf_{Guid.NewGuid():N}", null));
        logger.LogInformation("Simulated refund of {Amount} on {Reference}", amountMinor, providerReference);
        return result;
    }
}

public class CalendarOptions
{
    public double SimulatedFailureRate { get; set; } // 0..1, lets you watch retries in the logs
    public string WebhookSecret { get; set; } = "";
}

/// <summary>
/// SIMULATED external calendar (stands in for Google Calendar / Microsoft Graph).
/// It only logs; no event is created anywhere.
/// </summary>
public class SimulatedCalendarProvider(ILogger<SimulatedCalendarProvider> logger, IOptions<CalendarOptions> options) : ICalendarProvider
{
    public string Name => "simulated";

    public Task<string> CreateEventAsync(CalendarEvent e, CancellationToken ct)
    {
        MaybeFail();
        var id = $"sim-evt-{e.BookingId:N}"; // deterministic id = naturally idempotent on retry
        logger.LogInformation("Simulated calendar CREATE {EventId} for booking {BookingId}", id, e.BookingId);
        return Task.FromResult(id);
    }

    public Task UpdateEventAsync(string externalEventId, CalendarEvent e, CancellationToken ct)
    {
        MaybeFail();
        logger.LogInformation("Simulated calendar UPDATE {EventId}", externalEventId);
        return Task.CompletedTask;
    }

    public Task DeleteEventAsync(string externalEventId, CancellationToken ct)
    {
        MaybeFail();
        logger.LogInformation("Simulated calendar DELETE {EventId}", externalEventId);
        return Task.CompletedTask;
    }

    private void MaybeFail()
    {
        if (Random.Shared.NextDouble() < options.Value.SimulatedFailureRate)
            throw new HttpRequestException("Simulated calendar provider returned 503.");
    }
}
