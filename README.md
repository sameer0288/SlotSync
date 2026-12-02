# SlotSync

**Hourly workspace marketplace**: book meeting rooms, conference halls, hot desks, private cabins, phone booths and
event spaces, across buildings in multiple cities. Hosts list spaces and see analytics; admins run the platform.

ASP.NET Core (.NET 10) · EF Core · SQL Server · JWT · React 19 + TypeScript · Vite · Tailwind · TanStack Query · Docker · GitHub Actions

## Features
- **Marketplace:** 6 cities, 12 buildings, 36 spaces (seed data), with search, filters, sorting and pagination
- **Smart slot finder:** date + duration + people + city + type + time window → free slots, respecting opening hours (in each city's time zone), existing bookings and per-space buffers
- **Booking:** a 15-minute hold, then (simulated) payment, then confirmed. Edit or reschedule, cancel with a refund policy, history
- **No double booking:** server-side overlap + buffer check with optimistic concurrency. 10 simultaneous requests → exactly 1 succeeds (tested)
- **Payments (simulated):** idempotency keys, decline simulation, refunds, a database-level double-charge guard
- **Calendar:** day and week views with booked, held and buffer blocks
- **Hosts:** buildings, spaces CRUD, pricing, booking rules, opening hours, reservations
- **Analytics:** revenue, utilization, cancellation rate, bookings per day, peak hours, top spaces, by city
- **Inbound / purchasing:** suppliers (GSTIN validated), purchase orders with server-calculated GST totals, draft → approval (orders above ₹50,000 need a second approver) → receive; goods receipt notes recording shipped / accepted / damaged / missing with batch + expiry, posted straight into the stock ledger (idempotent); inbound shipments with a validated status lifecycle and history, auto-marked delivered on receipt; late shipments flagged
- **Inventory (WMS core):** stock per bin and batch (on hand / reserved / available / damaged, expiry), stock in / out / bin-to-bin move with idempotency keys, FEFO reservation, adjustments with second-person approval, inter-warehouse transfers (dispatch → in transit → receive, shortages recorded), physical counts that post only the variance, and an append-only movement ledger. Stock can't go negative even under concurrent requests (single conditional SQL UPDATE; proven by 50 parallel stock-outs on SQL Server)
- **Warehouse master data:** warehouses with zoned bins (storage / receiving / dispatch / quarantine) and a bin-grid generator; 15 categories and 200+ products with SKU, EAN-13 barcode (check digit validated), GST slab, reorder level, expiry tracking; optimistic concurrency on product edits; per-user warehouse scope
- **Access control:** 12 built-in roles + custom roles, 45 permissions, enforced per endpoint on the backend; menu built from the user's permissions; users can't grant what they don't hold; disabling a user locks them out immediately
- **Admin:** users (multi-role), roles & permissions, enable/disable, audit log
- **Calendar sync (simulated):** outbox pattern + background worker with retries, backoff and timeouts, plus a webhook endpoint
- **Ops:** structured logs with correlation ids, ProblemDetails errors, rate limiting, `/health`, Swagger, Docker, CI

## Run locally

Prerequisites: .NET 10 SDK, Node 24, and Docker or Podman.

1. Start SQL Server (the dev connection string uses host port 14333):
```powershell
podman run -d --name slotsync-sql -e ACCEPT_EULA=Y -e "MSSQL_SA_PASSWORD=SlotSync_Dev_2026!" -p 14333:1433 mcr.microsoft.com/mssql/server:2022-latest
```

2. Start the API (creates the database, applies migrations and seeds ~22k bookings on first run, about 30 s):
```powershell
dotnet run --project backend/src/SlotSync.API --launch-profile http
```

3. Start the frontend:
```powershell
cd frontend; npm install; npm run dev
```

Open http://localhost:5173 · Swagger at http://localhost:5000/swagger

On Windows with Podman, `localhost` may try IPv4 first and time out. That's why the dev connection string uses `[::1],14333`. With Docker Desktop, `localhost,14333` works too.

### Demo accounts (local seed data only)
| Role | Email | Password |
|---|---|---|
| Member | member@slotsync.dev | `Password123!` |
| Workspace Host | host@slotsync.dev | `Password123!` |
| Super Admin | admin@slotsync.dev | `Password123!` |
| Org Admin, Warehouse / Inventory / Purchase / Sales / Finance / Transport Manager, Staff, Driver | orgadmin@, warehouse@, inventory@, purchase@, sales@, finance@, transport@, staff@, driver@ (all `@slotsync.dev`) | `Password123!` |

Warehouse scope in the seed: `warehouse@` and `staff@` → BLR-01 only; `inventory@` → BLR-01 + BOM-01.

### Run everything in containers
```powershell
copy .env.example .env
```
```powershell
docker compose up --build
```
Then open http://localhost:8080 (web) and http://localhost:5000/swagger (API, bound to this machine only).

`.env.example` starts a **demo** stack (`APP_ENVIRONMENT=Demo`, seed data, Swagger on). For a real deployment set `APP_ENVIRONMENT=Production`: the API then refuses to seed demo users and hides Swagger unless `ENABLE_SWAGGER=true`.

## Tests
```powershell
cd backend; dotnet test
```
- 74 unit tests: overlap and buffer rules, pricing, refunds, validation, slot math, state machine, document numbering, transaction rollback, RBAC sync and legacy-role mapping, the stock ledger (FEFO, reservations, damage, transfers, counts, idempotency, balance = Σ ledger), purchasing (GST rounding, PO workflow, receipts, shipments), and services (EF Core on SQLite + Moq gateway)
- 41 integration tests: the real API in memory via `WebApplicationFactory` (auth, authorization, CRUD, booking, 409 conflicts, the concurrency race, availability, webhook, Swagger hidden outside Development, and RBAC: 403s, disabled user → 401, privilege-escalation guard, custom roles, product CRUD + concurrency, warehouse scope, bin generator, stock API: 409 on over-issue, idempotent retries, approval by a second user, transfer destinations, purchase-to-receipt flow by different roles, GSTIN and PO validation)
- 9 **real SQL Server** tests (`SlotSync.DatabaseTests`): migrations apply and match the model, parallel document numbering, DB constraints, product edit conflicts, 10 simultaneous bookings for one slot → exactly 1 succeeds, 50 parallel stock-outs against 30 units → exactly 30 succeed, opposite-direction moves without deadlocks, simultaneous approvals posting once, and two parallel goods receipts unable to over-receive one PO. In CI they start a throw-away SQL Server with Testcontainers (Docker). Locally, point them at your dev container instead (a temporary `SlotSync_Test_<guid>` database is created and dropped):
```powershell
$env:SLOTSYNC_TEST_SQLSERVER="Server=[::1],14333;User Id=sa;Password=SlotSync_Dev_2026!;TrustServerCertificate=True"; dotnet test
```

## Docs
- [Architecture, double-booking strategy, security](docs/ARCHITECTURE.md)
- [Performance: real measurements and an 80× query fix](docs/PERFORMANCE.md)
- [Payments and calendar: what is simulated, and what production needs](docs/INTEGRATIONS.md)
- [Learning path and interview prep](docs/LEARNING.md)
