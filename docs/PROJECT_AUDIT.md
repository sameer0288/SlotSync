# Project audit (before the Warehouse & Logistics upgrade)

Audited: 2026-12-02, commit `46ec535` (main). Working tree clean.

## 1. What exists today
SlotSync is an **hourly workspace booking marketplace** (meeting rooms, desks, cabins, event spaces) across 6 cities.

| Area | State | Evidence |
|---|---|---|
| Solution | .NET 10 (SDK 10.0.404), `SlotSync.slnx`, 4 src + 2 test projects | `backend/` |
| Architecture | Clean Architecture: Domain → Application → Infrastructure → API | [EXISTING_ARCHITECTURE.md](EXISTING_ARCHITECTURE.md) |
| Database | SQL Server 2022 via EF Core 10, 2 migrations (`InitialCreate`, `AddPaymentsBookingIndex`), migrate-on-startup | `Infrastructure/Persistence` |
| Auth | JWT (HS256, 2h), PBKDF2 password hashing, 3 roles as an enum column (`Member`, `Host`, `Admin`), 2 policies | `AuthService`, `Program.cs` |
| Modules | Auth, users (admin), cities/buildings, spaces CRUD, availability + slot finder, bookings, simulated payments + refunds, analytics, audit log, simulated calendar sync (outbox + worker), webhook | `Application/*` |
| Frontend | React 19, TypeScript 7, Vite 8, Tailwind 4, React Router 7, TanStack Query 5, Axios; 17 pages; blue brand | `frontend/src` |
| Tests | 36 unit (rules, slot math, services on SQLite + Moq), 14 integration (`WebApplicationFactory` + SQLite file) — all pass | `backend/tests` |
| Ops | Structured logs, correlation ids, ProblemDetails, rate limiting, `/health`, Swagger, Dockerfiles, Compose, GitHub Actions (green) | |
| Seed | 100 users, 36 spaces, 22,481 bookings (deterministic) | `DataSeeder` |

**Must not break:** every endpoint under `/api/auth`, `/api/resources`, `/api/availability`, `/api/bookings`, `/api/analytics`, `/api/users`, `/api/locations`, `/api/cities`, `/api/categories`, the double-booking guarantee (concurrency test), idempotent payments, and the demo logins.

## 2. What the upgrade needs that does not exist
None of the warehouse domain exists yet: products, SKUs, warehouses/bins, inventory balances and movements, adjustments, transfers, reconciliation, suppliers, purchase orders, goods receipts, customers, sales orders, reservations, dispatch/shipments with status history, returns, invoices with tax/discount, partial payments, outstanding balances, document numbering, permission-based RBAC, warehouse-scoped access, the warehouse dashboard.

## 3. Technical debt and risks found in the current code

| # | Severity | Finding | Why it matters | Fix (milestone) |
|---|---|---|---|---|
| R1 | ✅ Fixed M1 | Rate limiter keys on `RemoteIpAddress`, but in Docker every request arrives from the nginx container. No `UseForwardedHeaders`. | In Compose, the "10 logins/min per IP" limit becomes **10 logins/min for everyone**. | Forwarded headers with known proxy (M1) |
| R2 | ✅ Fixed M2 | Roles are a single enum column; authorization is role-only (`HostOrAdmin`, `Admin`). | Can't express "Purchase Manager may approve POs in Warehouse A only". | Roles/Permissions tables + permission policies (M2) |
| R3 | ✅ Fixed M1 | `EnableRetryOnFailure` is on. Manual `BeginTransaction` without `CreateExecutionStrategy().ExecuteAsync(...)` throws at runtime. | Every multi-step inventory operation needs an explicit transaction. | Shared `ExecuteInTransactionAsync` helper (M1) |
| R4 | ✅ Fixed M3 (`SlotSync.DatabaseTests`) | Integration tests use SQLite. | SQLite has no `rowversion`, different locking; it cannot prove SQL Server concurrency. | Testcontainers SQL Server for concurrency tests (M3) |
| R5 | 🟡 Partly fixed M2 (deactivation now immediate; token still in localStorage) | JWT stored in `localStorage`, no refresh/revocation; a disabled user keeps access until expiry (2h). | XSS can steal tokens; deactivation is not immediate. | Permission lookup per request (cached) checks `IsActive`; refresh tokens later (M2, documented) |
| R6 | ✅ Fixed M1 | `Database:Seed` defaults to `true` in docker-compose; migrate-on-startup in all environments. | A production deploy would seed demo users with a known password. | Seed only in Development; migrations as a deploy step (M1) |
| R7 | ✅ Fixed M1 | Swagger UI is exposed in Production. | Leaks API surface. | Development only or behind auth (M1) |
| R8 | Low | Money is `long` paise (bookings) — the upgrade spec requires `decimal`. | Two money conventions in one codebase. | WMS uses `decimal(18,2)`; bookings unchanged, documented (decision D4) |
| R9 | Low | Analytics groups by UTC day; peak hours ignore DST inside a range. | Off-by-one-day near midnight IST. Documented shortcut. | Leave; note |
| R10 | Low | `AuditLogs` grows unbounded; no retention. | Table bloat over years. | Retention job later (documented) |
| R11 | ✅ Fixed M1 | Frontend lint: 8 warnings (`Date.now()` in render, setState in effect). CI uses actions on deprecated Node 20. | Noise; future CI break. | Clean up in M1 |
| R12 | Low | No frontend tests. | UI regressions undetected. | Vitest for critical hooks/components (M8) |

Performance: list endpoints use projection + paging + `AsNoTracking`; availability uses 2 queries (no N+1); a measured index fix exists ([PERFORMANCE.md](PERFORMANCE.md)). No current hot spots.

## 4. Recommendation in one paragraph
Keep the solution, the layering and the conventions — they are sound. Add the warehouse system as a **second product module inside the same app** (same DB, same auth, same UI shell), introduce **permission-based RBAC** that both modules use, re-theme the UI to the green reference design, and build inventory on **balances + immutable transactions with atomic conditional updates**. Details: [IMPLEMENTATION_PLAN.md](IMPLEMENTATION_PLAN.md), [TECHNICAL_DECISIONS.md](TECHNICAL_DECISIONS.md).
