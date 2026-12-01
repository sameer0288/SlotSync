using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SlotSync.Application;
using SlotSync.Application.Common;
using SlotSync.Domain.Enums;
using SlotSync.Infrastructure.Persistence;

namespace SlotSync.Infrastructure.Jobs;

/// <summary>
/// Runs every 30 s:
///  1. Expires unpaid holds and marks finished bookings Completed (bulk SQL updates).
///  2. Processes the calendar outbox with retries + exponential backoff.
/// Outbox pattern: the booking and its "sync me" row are saved in one transaction, so a crash
/// between "booking saved" and "calendar called" can never lose the sync.
/// </summary>
public class BackgroundWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<BackgroundWorker> logger) : BackgroundService
{
    private const int MaxAttempts = 5;
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Background worker iteration failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        // BackgroundService is a singleton; DbContext is scoped. So we create our own scope per run.
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var calendar = scope.ServiceProvider.GetRequiredService<ICalendarProvider>();
        var now = clock.GetUtcNow().UtcDateTime;

        var (expired, completed) = await BookingMaintenance.RunAsync(db, now, ct);
        if (expired + completed > 0)
            logger.LogInformation("Maintenance: {Expired} holds expired, {Completed} bookings completed", expired, completed);

        var jobs = await db.CalendarSyncJobs
            .Where(j => j.Status == CalendarSyncStatus.Pending && j.NextAttemptUtc <= now)
            .OrderBy(j => j.Id).Take(50).ToListAsync(ct);

        foreach (var job in jobs)
        {
            var b = await db.Bookings.AsNoTracking().Where(x => x.Id == job.BookingId)
                .Select(x => new { x.Id, x.StartUtc, x.EndUtc, Title = x.Resource.Name, Loc = x.Resource.Location.Name + ", " + x.Resource.Location.Address, x.User.Email })
                .FirstAsync(ct);
            var evt = new CalendarEvent(b.Id, $"SlotSync: {b.Title}", b.Loc, b.StartUtc, b.EndUtc, b.Email);

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(CallTimeout);

                if (job.Operation == CalendarSyncOperation.Create)
                {
                    job.ExternalEventId = await calendar.CreateEventAsync(evt, timeout.Token);
                }
                else
                {
                    var create = await db.CalendarSyncJobs.AsNoTracking()
                        .Where(j => j.BookingId == job.BookingId && j.Operation == CalendarSyncOperation.Create)
                        .Select(j => new { j.Status, j.ExternalEventId }).FirstOrDefaultAsync(ct);
                    // Keep ordering: an update/delete must wait until the event exists.
                    if (create?.Status == CalendarSyncStatus.Pending)
                        throw new InvalidOperationException("Create has not been synced yet.");
                    var externalId = create?.ExternalEventId; // null = event never created, nothing to update/delete
                    if (externalId is not null)
                    {
                        if (job.Operation == CalendarSyncOperation.Update) await calendar.UpdateEventAsync(externalId, evt, timeout.Token);
                        else await calendar.DeleteEventAsync(externalId, timeout.Token);
                    }
                    job.ExternalEventId = externalId;
                }
                job.Status = CalendarSyncStatus.Succeeded;
                job.LastError = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                job.Attempts++;
                job.LastError = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
                job.NextAttemptUtc = now.AddMinutes(Math.Pow(2, job.Attempts)); // 2, 4, 8, 16 min
                if (job.Attempts >= MaxAttempts) job.Status = CalendarSyncStatus.Failed;
                logger.LogWarning("Calendar sync job {JobId} ({Operation}) attempt {Attempt} failed: {Error}",
                    job.Id, job.Operation, job.Attempts, job.LastError);
            }
            await db.SaveChangesAsync(ct);
        }
    }
}
