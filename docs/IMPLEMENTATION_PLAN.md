# Implementation plan — Warehouse & Logistics upgrade

Each milestone ends with: build, all tests (old + new), migration applied to the local DB, existing workspace flows smoke-tested in the browser, docs updated, one commit. Nothing is pushed to production; no deploy.

| # | Milestone | Delivers | Depends on | Main risks |
|---|---|---|---|---|
| M1 | **Hardening + foundations** | Fix R1 (forwarded headers), R3 (`ExecuteInTransactionAsync`), R6/R7 (seed + Swagger dev-only), R11 (lint, CI action versions); `DocumentSequences`; state-machine helper; green theme + new sidebar shell (workspace pages re-themed, no behaviour change) | — | Re-theme touches every page → visual regressions (browser check each page) |
| M2 | **RBAC** | Roles/Permissions/RolePermissions/UserRoles/UserWarehouses, migration of existing enum roles, `[RequirePermission]` policy provider + cached handler, `/auth/me` returns permissions, roles & users admin UI, escalation guard | M1 | Breaking existing role checks → keep old policies mapped onto permissions; existing integration tests must stay green |
| M3 | **Warehouses, products, categories** | CRUD APIs + pages, bins/zones, product images (URL), barcode/SKU uniqueness; Testcontainers SQL Server test project | M2 | Testcontainers needs Podman socket on Windows |
| M4 | **Inventory core** | Balances + ledger, stock in/out, reserve/release, adjustments with approval, transfers (out → in-transit → in), stock counts/reconciliation, movement history page; **concurrency test: 50 parallel stock-outs never go negative** | M3 | Locking/deadlocks → single-statement updates, consistent lock order (by BalanceId) for transfers |
| M5 | **Inbound** | Suppliers, POs (approval, totals, tax), GRNs with partial/damaged/missing, inbound shipments | M4 | Over-receipt rules, rounding |
| M6 | **Outbound** | Customers, sales orders (availability check + reservation), dispatch/shipments with validated lifecycle + history, delivery tracking page | M4 | Reservation leaks on cancel → release in same transaction; tests |
| M7 | **Returns + finance** | Customer/supplier returns with inspection (damaged → `Damaged`, never sellable), purchase/sales invoices from orders, partial payments, outstanding balances | M5, M6 | Decimal rounding per line vs total → round per line, documented |
| M8 | **Dashboard + analytics (reference design)** | Overview KPIs (all real), stock-flow chart (received vs dispatched, hatched bars, warehouse/category/date filters), stock alerts, shipment timeline, warehouse utilization (stacked by zone), analytics page; Vitest for key UI logic | M4–M7 | Slow aggregates → indexes from DATABASE_DESIGN, measure with DMVs |
| M10 | **TMS: fleet + trip planning** | Carriers, vehicles, drivers, product weight/volume, trips with capacity check, dispatch — see [TMS_PLAN.md](TMS_PLAN.md) | M6 | Double-assignment of a vehicle → filtered unique index + test |
| M11 | **TMS: execution + cost** | Stops, proof of delivery, failed delivery and re-plan, driver mobile view, rate cards, trip cost allocation | M10 | Rounding in cost split |
| M12 | **TMS: dashboard + reports** | On-time %, fleet utilisation, cost/km, transport seed data | M11 | — |
| M13 | **Seed, reliability, docs** (was M9; runs last so docs describe the finished system) | Realistic WMS + TMS seed via services, health checks for DB, backup/restore runbook, README rewrite (Mermaid diagrams, setup, API examples, roles), API_REFERENCE, SECURITY, DEPLOYMENT, AI_ROADMAP, FAILURE_RECOVERY; Implemented / Partial / Planned table | all | Docs drifting from code → written last, checked against Swagger |

Spec milestones 1–14 map onto these: audit (done) → M1; DB design spread across M2–M7 (one migration per milestone); testing, performance, logging and deployment are part of **every** milestone rather than left to the end.

## Out of scope for this upgrade (documented as Planned)
Multi-tenancy (D2), refresh tokens / httpOnly cookies, real carrier APIs, live GPS tracking and route optimisation (TMS roadmap), real payment gateway, AI scanner/assistant (interfaces + roadmap only, D13), barcode camera scanning, email/SMS notifications, PDF invoice rendering, cloud deployment.

## Size estimate
Roughly 50 new tables, ~100 endpoints, ~36 pages, ~130 new tests. Module coverage: [PRODUCT_SCOPE.md](PRODUCT_SCOPE.md). Built incrementally; each milestone is usable on its own.

## Progress
| Milestone | Status | Verified |
|---|---|---|
| M1 Hardening + foundations | ✅ Done | 43 unit + 15 integration tests pass; migration `AddDocumentSequences` applied to local DB (22,482 bookings intact); 15 pages checked in browser at 1366px and 375px, no console errors; lint 0 warnings |
| M2 RBAC | ✅ Done | 46 unit + 24 integration tests pass (9 new RBAC integration tests: 403s, disabled user → 401, escalation guard, custom roles, built-in read-only, self-registration); migration `AddRbac` applied: 109 existing users mapped (0 without role), 22k bookings intact; sidebar verified for member / host / finance / org admin / super admin; booking + payment flow still works |
| M3 Warehouses, products, categories | ✅ Done | 46 unit + 34 integration + **5 real SQL Server** tests pass (migrations match model; 30 parallel document numbers unique and gap-free; DB constraints; product edit conflict; 10 parallel bookings → 1 wins). Migration `AddWarehousesAndProducts` applied; seed: 3 DCs, 120 bins, 15 categories, 216 products. UI checked: products add/search/duplicate error, warehouse detail + bin generator, mobile layout. Found and fixed: HTML `pattern` attributes invalid under the browser's `v` regex flag; a too-broad catch that labelled every DB error as 'duplicate SKU' |
| M4 Inventory core | ✅ Done | 59 unit + 38 integration + 8 SQL Server tests pass. New on SQL Server: 50 parallel stock-outs vs 30 units → exactly 30 succeed, stock ends at 0; 40 opposite-direction moves → no deadlock, total unchanged; 5 simultaneous approvals → posted once. Seed: 1,514 balances, 27,865 ledger rows (90 days), SQL invariant check = 0 violations (re-checked after UI testing). UI verified: stock list, approve adjustment (requester ≠ approver), dispatch/receive transfer with shortage, count → post variance, movements ledger. Bugs found and fixed: stale tracked balance after ExecuteUpdate (identity map), scoped managers couldn't pick a transfer destination, Receive button shown without destination access |
