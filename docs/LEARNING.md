# Learning path: understand every line of SlotSync

The code is complete, but **you** need to be able to explain and defend it. Work through these milestones in order.
For each one: read the files, answer the questions *out loud without looking*, do the exercise, then ask your
mentor (Claude) to review your answer.

---

## Milestone 1 — C# basics through the Domain layer
**Read:** `backend/src/SlotSync.Domain/` (Entities.cs, Enums.cs, BookingRules.cs)

| C# you'll see | What it is | JS/Python equivalent |
|---|---|---|
| `public class Booking { public Guid Id { get; set; } }` | class with an auto-property | `class Booking { id }` |
| `= [];` | collection expression (empty list) | `= []` |
| `string?` | nullable reference (may be null) | `string \| null` in TS |
| `record struct TimeRange(DateTime Start, DateTime End)` | small immutable value type with value equality | frozen dataclass |
| `public static bool Conflicts(...) =>` | expression-bodied method | arrow function |
| `class DomainException(string message) : Exception(message)` | primary constructor + inheritance | `class X extends Error` |
| `throw new DomainException("...")` | exceptions | `throw new Error()` |

**Questions:** Why is the interval half-open `[start, end)`? Why is money stored as `long` paise? What does `string?` change?
**Exercise:** In `BookingRulesTests`, add a test for a 30-minute buffer where a booking starts exactly at the buffer end. Run `dotnet test`.

## Milestone 2 — LINQ and the slot algorithm
**Read:** `SlotCalculator.cs`, `SlotCalculatorTests.cs`
- `Where` = `filter`, `Select` = `map`, `OrderBy` = sort, `Any` = `some`, `Sum`, `ToList`, `ToLookup` (group into a dictionary of lists)
**Questions:** Walk through `FreeWindows` with open 9–17, bookings 10–11 and 13–14, buffer 15. Why merge first?
**Exercise:** Write `Slots` yourself on paper for a 9:10–12:00 window, 60 min, 30-min step.

## Milestone 3 — async/await and dependency injection
**Read:** `Application/DependencyInjection.cs`, `Infrastructure/DependencyInjection.cs`, `API/Program.cs`
- `async Task<T>` ≈ `async function(): Promise<T>`. `await` frees the thread while the DB works.
- `CancellationToken` = AbortController: if the client disconnects, the SQL query is cancelled.
- DI: you *register* `services.AddScoped<BookingService>()` once; constructors *ask* for what they need.
  Express has no built-in DI. It's like passing `db` into every route factory, but done automatically.
- Lifetimes: Singleton (one forever), Scoped (one per HTTP request), Transient (new every time).
**Questions:** Why is `AppDbContext` scoped and `PasswordHasher` a singleton? Why does `BackgroundWorker` call `CreateScope()`?

## Milestone 4 — ASP.NET Core pipeline
**Read:** `Program.cs` (middleware order), `ApiInfrastructure.cs`, `Controllers.cs`
- Middleware = Express `app.use()`, in order. Authentication must come before Authorization.
- `[ApiController]` = automatic 400 on invalid DTOs. `[Authorize(Policy=...)]` = route guard.
- `GlobalExceptionHandler` = Express error middleware `(err, req, res, next)`.
**Exercise:** Add `GET /api/bookings/my/count` returning the number of upcoming bookings. Write an integration test for it.

## Milestone 5 — EF Core and SQL
**Read:** `AppDbContext.cs`, the `Migrations/` folder, `ResourceService.SearchAsync`, `docs/PERFORMANCE.md`
- `IQueryable` = a query *being built* (no SQL yet). `ToListAsync()` runs it. `IEnumerable` = already in memory.
- `AsNoTracking()` for read-only queries (no change-tracking overhead).
- `Select(new Dto(...))` = projection (SELECT only those columns). `Include()` = JOIN and load whole entities.
- N+1: a query per row inside a loop. Avoided in `AvailabilityService` (2 queries total).
**Commands:**
```powershell
dotnet ef migrations add MyChange -p src/SlotSync.Infrastructure -s src/SlotSync.API -o Persistence/Migrations
```
**Exercise:** Turn on SQL logging (`Microsoft.EntityFrameworkCore.Database.Command: Information`), call `GET /api/resources?cityId=1`, and explain each part of the SQL.

## Milestone 6 — Booking concurrency (the interview centrepiece)
**Read:** `BookingService.CreateAsync`, the concurrency integration test, the ARCHITECTURE.md section.
**Questions:** What happens if you remove `resource.BookingVersion = Guid.NewGuid()`? (Try it: the concurrency test fails.)
Why retry instead of returning 409 immediately? Compare this with SERIALIZABLE + UPDLOCK.

## Milestone 7 — Auth and security
**Read:** `AuthService.cs`, `AuthInfrastructure.cs`, the JWT setup in `Program.cs`
- JWT = `header.payload.signature` (base64url). Paste a token into jwt.io: the payload is *readable*, only *tamper-proof*.
- Authentication = who are you (401). Authorization = what you may do (403).
**Questions:** Why the dummy hash on unknown emails? Why 404 instead of 403 for someone else's booking? How would you revoke a JWT?

## Milestone 8 — React frontend
**Read:** `api/client.ts`, `auth/AuthContext.tsx`, `api/hooks.ts`, `pages/SpaceDetail.tsx`, `pages/Checkout.tsx`
**Questions:** Why is search state in the URL? Why does Checkout keep the idempotency key in a `useRef`? What does `keepPreviousData` do?

## Milestone 9 — Testing, Docker, CI
**Read:** `tests/`, `backend/Dockerfile`, `docker-compose.yml`, `.github/workflows/ci.yml`
**Questions:** What does `WebApplicationFactory` replace, and what does it keep real? Why are integration tests on SQLite, and what does that *not* prove (SQL Server-specific behaviour)?

---

## Debugging skills to practise
1. **Compiler errors:** `CS0029` (type mismatch), `CS1061` (no such member: usually a missing `using` or package). We hit `CS1061 AsSplitQuery` while building this: it lives in the relational package, which Application doesn't reference.
2. **Breakpoints:** in VS Code or Rider, set one in `BookingService.CreateAsync`, then book a slot and inspect `resource.BookingVersion`.
3. **Logs:** every request logs `METHOD path -> status in N ms`, with a `CorrelationId` scope. Find a 409 by its id.
4. **SQL:** `sys.dm_exec_query_stats` (see PERFORMANCE.md) shows which query is slow and how many pages it reads.

## Real problems we hit while building this (good interview stories)
- **.NET 11 packages don't install on .NET 10** (NU1202): pinned EF Core and ASP.NET packages to `10.*`.
- **Windows reserved port / IPv4 vs IPv6:** SQL Server in Podman was reachable only on `[::1]`.
- **Slow admin list (311 ms):** a filtered unique index couldn't serve an unfiltered lookup. Fixed with a covering index (32 ms).
- **A test that was wrong, not the code:** the "late cancel" test booked 28 h ahead with a 24 h policy. Reading the failure carefully mattered more than "fixing" the code.

## Interview question bank
**C#:** value vs reference types · `record` vs `class` · `IEnumerable` vs `IQueryable` · `async void` dangers · `Task.WhenAll` · nullable reference types · LINQ deferred execution.
**ASP.NET Core:** middleware order · DI lifetimes and captive dependencies · model validation · ProblemDetails · minimal APIs vs controllers · rate limiting · CORS preflight.
**EF Core:** change tracking · `AsNoTracking` · migrations in CI/CD · N+1 · split vs single queries · concurrency tokens · owned types · `ExecuteUpdate`.
**SQL:** clustered vs non-clustered index · covering index / INCLUDE · filtered index limits · isolation levels · deadlocks · reading an execution plan.
**System design:** "Design a room booking system for 10k offices." Cover sharding by city/tenant, the availability cache, the outbox, webhooks, payments, and the reconciliation job.
**Project walkthrough (2 min):** problem → architecture → the double-booking solution → a measured performance fix → what you'd do next (real payments, refresh tokens, pre-aggregated analytics, multi-currency).
