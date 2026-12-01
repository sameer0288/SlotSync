# Performance notes (real measurements)

Environment: laptop, SQL Server 2022 in a Podman container, API in Debug via `dotnet run`, data from the seeder
(100 users, 36 spaces, **22,481 bookings**, 22,481 payments). Times = average of 5 warm HTTP calls from PowerShell.
These are local numbers to compare *before vs after*, not production benchmarks.

| Endpoint | Avg | Notes |
|---|---|---|
| `GET /api/resources?cityId=1` | 8.9 ms | Projection + OFFSET/FETCH paging |
| `POST /api/availability/search` (all cities) | 37.2 ms | 2 SQL queries total, slot math in C# |
| `GET /api/analytics/overview` (90 days) | 25.7 ms | One GROUP BY with conditional aggregates |
| `GET /api/analytics/resource-utilization` (90 days) | 17.9 ms | Covering index on `StartUtc` |
| `GET /api/bookings` (admin, page 1) — **before** | **311 ms** | 46,831 logical reads in SQL |
| `GET /api/bookings` (admin, page 1) — **after** | **32.5 ms** | 351 logical reads in SQL |

## Case study: the bookings list was 10× slower than everything else

**Symptom.** Page 1 of the admin bookings list (20 rows) took ~300 ms.

**Diagnosis.** SQL Server's `sys.dm_exec_query_stats` showed the query averaged 303 ms and **46,831 logical
reads** (8 KB pages) to return 20 rows. The generated SQL contained two correlated subqueries per row:

```sql
(SELECT TOP(1) p.Status FROM Payments p WHERE b.Id = p.BookingId ORDER BY p.CreatedAtUtc DESC),
(SELECT SUM(p0.RefundedAmountMinor) FROM Payments p0 WHERE b.Id = p0.BookingId)
```

Payments had only a **filtered** unique index on `BookingId` (`WHERE [Status] <> 2`, the double-charge guard).
SQL Server can only use a filtered index when the query has a matching predicate, so `WHERE BookingId = @id`
could not use it, and each row scanned the Payments table.

**Fix.** A normal index on `Payments(BookingId)` that INCLUDEs the columns the subqueries read
(migration `AddPaymentsBookingIndex`).

**Result.** 303 ms → 3.7 ms in SQL (46,831 → 351 reads); 311 ms → 32 ms end to end.

**Lesson (interview answer).** "I don't guess at performance. I measured, read the actual SQL and its reads in
SQL Server's DMVs, found a filtered index that couldn't serve an unfiltered lookup, added a covering index and
measured again."

## How to reproduce

```powershell
# 1. See the SQL EF generates: set this in appsettings.Development.json
#    "Microsoft.EntityFrameworkCore.Database.Command": "Information"
# 2. Slowest queries on the server:
SELECT TOP 5 qs.execution_count, qs.total_elapsed_time/qs.execution_count/1000 AS avg_ms,
       qs.total_logical_reads/qs.execution_count AS avg_reads, st.text
FROM sys.dm_exec_query_stats qs CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) st
ORDER BY avg_ms DESC;
# 3. In SSMS / Azure Data Studio: paste the query, "Include Actual Execution Plan", look for Scans vs Seeks.
```

## Indexes and why each exists

| Index | Serves |
|---|---|
| `Bookings(ResourceId, StartUtc) INCLUDE (EndUtc, Status, HoldExpiresUtc)` | Overlap check, calendar, availability |
| `Bookings(UserId, StartUtc)` | "My bookings" |
| `Bookings(StartUtc) INCLUDE (Status, ResourceId, UserId, AmountMinor, DurationMinutes)` | Analytics by date range |
| `Bookings(Status, HoldExpiresUtc)` | Background job expiring unpaid holds |
| `Payments(BookingId) INCLUDE (...)` | Payment status/refund per booking (the fix above) |
| `UX_Payments_Booking_Active` (filtered unique) | Correctness: one non-failed payment per booking |
| `Payments(IdempotencyKey)` unique | Correctness: retries never double-charge |
| `Users(Email)` unique | Login lookup + no duplicate accounts |

## Analytics: compute live, cache, or pre-aggregate?

- **Now (≈22k rows):** compute live with GROUP BY over an indexed date range. Under 30 ms, always fresh.
- **~1M+ bookings:** add a short cache (e.g. `IMemoryCache`/Redis for 60 s). Dashboards tolerate slightly stale numbers.
- **10M+ / many tenants:** pre-aggregate into a `DailyResourceStats(ResourceId, Date, Bookings, Minutes, Revenue)` table,
  updated by the background worker. Dashboards read a few hundred rows instead of millions.
