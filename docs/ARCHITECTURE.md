# SlotSync architecture

## The product
SlotSync is a **marketplace for hourly workspace**: meeting rooms, conference halls, hot desks, private cabins,
phone booths and event spaces, across many buildings in many cities.

- **Members** search by city/date/duration/people, see live free slots, reserve, pay, edit and cancel.
- **Hosts** list buildings and spaces, set prices, opening hours and booking rules, see reservations and analytics.
- **Admins** run the platform: users and roles, audit log, platform-wide analytics.

## The one-sentence version
React (browser) → HTTP/JSON + JWT → ASP.NET Core API → EF Core → SQL Server.

```
┌──────────── React + TS (Vite) ────────────┐
│ pages → TanStack Query → axios (/api)     │
└───────────────────┬───────────────────────┘
                    │ JSON, Authorization: Bearer <JWT>
┌───────────────────▼───────────────────────┐
│ SlotSync.API      controllers, middleware │  ← HTTP concerns only
│ SlotSync.Application  services, DTOs,     │  ← business workflows
│                   interfaces              │
│ SlotSync.Domain   entities, rules,        │  ← pure logic, no dependencies
│                   SlotCalculator          │
│ SlotSync.Infrastructure  EF Core, JWT,    │  ← talks to the outside world
│   payment gateway, calendar, worker       │
└───────────────────┬───────────────────────┘
                    │ SQL
              SQL Server 2022
```

**Dependency rule:** arrows point inward. Domain references nothing. Application references Domain.
Infrastructure implements Application's interfaces. API wires everything together with dependency injection.

### Pragmatic choices (and their trade-offs)

| Choice | Why | Trade-off / alternative |
|---|---|---|
| Application uses `DbSet<T>` via `IAppDbContext` (no repository per entity) | EF Core's DbContext already *is* a repository + unit of work. Avoids dozens of pass-through classes. | Application depends on the EF Core *abstraction* package (not SQL Server). A stricter variant adds repositories. |
| Services (`BookingService`) instead of MediatR/CQRS | Easy to read and debug for a project this size. | CQRS helps when reads and writes scale or evolve separately. |
| Manual DTO mapping in `Select(...)` | The projection is translated to SQL (only needed columns). No mapping library. | AutoMapper saves typing but hides what SQL runs. |
| DataAnnotations validation on DTO records | Built in, automatic 400 via `[ApiController]`. Business rules live in Domain. | FluentValidation for complex, conditional rules. |
| Soft delete for spaces | Past bookings, invoices and analytics still reference them. | Hard delete would break history. |
| Money as `long` paise (`AmountMinor`) | Integers never have floating-point rounding errors and work on every database. | `decimal(18,2)` is also fine on SQL Server. |
| All times stored UTC; opening hours stored in the city's local time | A Mumbai room opens at 08:00 Mumbai time regardless of where the user is. | — |

## The hard part: preventing double booking

1. **Rule** (`BookingRules.Conflicts`): two bookings conflict if they overlap after adding the space's buffer
   after each one. Intervals are half-open `[start, end)`, so 10:00–11:00 and 11:00–12:00 don't overlap (with no buffer).
2. **Check** (`BookingService.EnsureNoOverlap`): one indexed SQL `EXISTS` query for active bookings
   (Confirmed, Completed, or Pending with an unexpired 15-minute payment hold).
3. **Race condition:** two requests can both run step 2, see nothing, and both insert. To stop this:
   - `Resource.BookingVersion` is an EF **concurrency token**.
   - Every booking insert also sets `BookingVersion = new Guid` in the **same transaction** (one `SaveChanges`).
   - EF's UPDATE is `... WHERE Id = @id AND BookingVersion = @old`. The second writer updates 0 rows, so EF throws
     `DbUpdateConcurrencyException` and the whole transaction (including its booking insert) rolls back.
   - We retry from scratch (up to 3 times). The retry now sees the first booking, so it returns **409 Conflict**
     if it overlaps, or succeeds if it was a different time.
   - Proven by the integration test `Concurrent_requests_for_the_same_slot_create_exactly_one_booking`
     (10 parallel requests → exactly 1 × 201 and 9 × 409).

**Alternatives considered:**

| Approach | Pros | Cons |
|---|---|---|
| Optimistic token on parent row (**chosen**) | Works on any database, no long locks, easy to test | Serializes bookings *per resource* (fine: one room isn't booked 1000×/s) |
| `SERIALIZABLE` transaction + `UPDLOCK, HOLDLOCK` hint | Classic SQL Server answer | Raw SQL / provider-specific; deadlock handling needed |
| `sp_getapplock` per resource | Simple named lock | SQL Server only |
| Exclusion constraint (`EXCLUDE USING gist`) | The DB itself forbids overlaps | PostgreSQL only; no buffer logic |
| Unique index on (ResourceId, StartUtc) | Trivial | Only stops *identical* starts, not overlaps |

## Slot finder algorithm (`SlotCalculator`)
1. **Open windows:** opening hours for that local date, converted to UTC with the city's time zone.
2. **Busy windows:** existing active bookings, each widened by the buffer on both sides, then merged.
3. **Free windows:** walk the sorted busy list, cutting it out of each open window (like subtracting intervals on a number line).
4. **Slots:** every start on a 30-minute grid where `start + duration` still fits in a free window and is in the future.

It's pure C# with no database or clock, so it's unit tested directly. The service loads all candidate resources
and **all their bookings in 2 queries total** (no N+1), then runs the algorithm in memory.

## Payments (simulated) and idempotency
`POST /bookings` → **Pending** booking that holds the slot for 15 minutes → `POST /bookings/{id}/pay` with an
`Idempotency-Key` header → gateway → **Confirmed** (or Failed, and the user can retry).
- The same key replayed returns the first result (no double charge). Unique index on `IdempotencyKey`.
- Filtered unique index "one non-failed payment per booking" stops two *different* keys charging twice.
- The gateway is **simulated** (`SimulatedPaymentGateway`). See [INTEGRATIONS.md](INTEGRATIONS.md) for the real thing.

## Background worker and outbox
`BackgroundWorker` (a hosted service, every 30 s): expires unpaid holds, marks finished bookings Completed (bulk SQL
`ExecuteUpdate`), and processes `CalendarSyncJobs`. Those rows are written **in the same transaction** as the booking
change (the outbox pattern), so a crash can't lose a sync. Failures retry with exponential backoff (2, 4, 8, 16 min),
a 10 s timeout per call, and give up after 5 attempts.

## Security summary
- Passwords: ASP.NET Core Identity `PasswordHasher` (PBKDF2-HMAC-SHA512, salted, 100k iterations). Never stored in plain text.
- JWT (HS256), 2-hour expiry, validated issuer/audience/lifetime/signature. Claims: `sub`, `email`, `name`, `role`.
  Logout = the client deletes the token (stateless). Refresh tokens + revocation would be the next step.
- Authorization: role policies (`HostOrAdmin`, `Admin`) on controllers, plus ownership checks in services
  (a host can only edit their own buildings; other people's bookings return 404, so their existence isn't leaked).
- SQL injection: all queries are LINQ → parameterized SQL. No string-built SQL.
- Rate limiting: 10 auth requests/min per IP, 30 booking writes/min per user.
- CORS: only the configured frontend origins. In Docker the frontend proxies `/api`, so it's same-origin.
- Secrets: `Jwt__Key`, connection string and webhook secret come from environment variables (`.env` in Compose). The dev key in `appsettings.Development.json` is for local use only.
- Errors: a global handler returns RFC 7807 ProblemDetails. 500s show a generic message plus a correlation id (no stack traces).
- Logs: structured, with a correlation id per request. They never contain passwords, tokens or card data.
- Audit log: logins, bookings, payments, space/user changes.
- Known shortcut: the JWT is in `localStorage` (XSS-readable). The upgrade path is an httpOnly refresh cookie.

## Folder structure
```
SlotSync/
├── backend/
│   ├── SlotSync.slnx
│   ├── Dockerfile
│   ├── src/
│   │   ├── SlotSync.Domain/          Entities, Enums, Exceptions, Rules (BookingRules, SlotCalculator)
│   │   ├── SlotSync.Application/     Auth, Bookings, Payments, Availability, Analytics, Resources, Catalog, Users
│   │   ├── SlotSync.Infrastructure/  Persistence (DbContext, configs, migrations, seeder), Auth, Integrations, Jobs
│   │   └── SlotSync.API/             Program.cs, Controllers, Infrastructure (middleware, error handler)
│   └── tests/
│       ├── SlotSync.UnitTests/        rules, slot math, services with Moq + SQLite
│       └── SlotSync.IntegrationTests/ WebApplicationFactory: real HTTP pipeline
├── frontend/                          React + TS + Vite + Tailwind + TanStack Query
├── docs/
├── docker-compose.yml
└── .github/workflows/ci.yml
```
