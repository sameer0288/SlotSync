using Microsoft.EntityFrameworkCore;
using SlotSync.Domain.Entities;

namespace SlotSync.Application.Common;

public static class DocumentNumbers
{
    /// <summary>
    /// Next number for a prefix in a year, e.g. "PO" -> "PO-2026-000042". Call it INSIDE
    /// ExecuteInTransactionAsync: the UPDATE row-locks the counter until commit, so two concurrent
    /// callers can never get the same number, and a rolled-back document gives its number back.
    /// </summary>
    public static async Task<string> NextAsync(IAppDbContext db, string prefix, int year, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            // Atomic in SQL: UPDATE DocumentSequences SET NextValue = NextValue + 1 WHERE Prefix=@p AND Year=@y
            var updated = await db.DocumentSequences
                .Where(s => s.Prefix == prefix && s.Year == year)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.NextValue, x => x.NextValue + 1), ct);

            if (updated == 1)
            {
                var next = await db.DocumentSequences.AsNoTracking()
                    .Where(s => s.Prefix == prefix && s.Year == year).Select(s => s.NextValue).FirstAsync(ct);
                return Format(prefix, year, next - 1);
            }

            // First document of this prefix/year: create the counter. If another request created it at the
            // same moment, the primary key rejects ours and we loop back to the UPDATE.
            var counter = db.DocumentSequences.Add(new DocumentSequence { Prefix = prefix, Year = year, NextValue = 2 }).Entity;
            try
            {
                await db.SaveChangesAsync(ct);
                // Later increments use ExecuteUpdate, so a tracked copy would only ever be stale.
                db.ChangeTracker.Entries<DocumentSequence>().Where(e => e.Entity == counter).ToList().ForEach(e => e.State = EntityState.Detached);
                return Format(prefix, year, 1);
            }
            catch (DbUpdateException) when (attempt < 2)
            {
                db.ChangeTracker.Entries<DocumentSequence>().ToList().ForEach(e => e.State = EntityState.Detached);
            }
        }
    }

    public static string Format(string prefix, int year, int value) => $"{prefix}-{year}-{value:D6}";
}
