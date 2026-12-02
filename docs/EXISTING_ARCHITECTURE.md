# Existing architecture (as of commit 46ec535)

Full detail of the current design lives in [ARCHITECTURE.md](ARCHITECTURE.md). This is the summary used for upgrade planning.

```mermaid
flowchart LR
  UI[React SPA<br/>TanStack Query + Axios] -->|JSON + JWT| API
  subgraph Backend [.NET 10]
    API[SlotSync.API<br/>controllers, middleware, auth] --> APP[SlotSync.Application<br/>services, DTOs, IAppDbContext]
    API --> INF[SlotSync.Infrastructure<br/>EF Core, JWT, gateways, worker]
    INF --> APP
    APP --> DOM[SlotSync.Domain<br/>entities, rules]
  end
  INF -->|EF Core| DB[(SQL Server 2022)]
```

## Conventions worth keeping
| Convention | Where |
|---|---|
| Thin controllers in one file, one service per feature area | `API/Controllers/Controllers.cs`, `Application/<Area>/<Area>Service.cs` |
| Application talks to `IAppDbContext` (DbSets), no repository per entity | `Application/Common/Abstractions.cs` |
| DTOs are C# `record`s next to their service; validation via DataAnnotations; business rules throw `DomainException` (400), `ConflictException` (409), `NotFoundException` (404), `ForbiddenException` (403) | `Domain/Exceptions`, `GlobalExceptionHandler` |
| LINQ projections to DTOs (`Expression<Func<T,Dto>>`) for reads | e.g. `BookingService.Projection` |
| `PagedResult<T>` + `ToPagedAsync` (page size capped at 100) | `Application/Common/Helpers.cs` |
| `TimeProvider` injected for testable time; all `DateTime` stored UTC via a value converter | `AppDbContext.ConfigureConventions` |
| Audit via `db.Audit(...)` in the same `SaveChanges` | `AuditExtensions` |
| Outbox table + `BackgroundWorker` for external calls | `CalendarSyncJob`, `Jobs/BackgroundWorker.cs` |
| Optimistic concurrency token on a parent row to serialize writers | `Resource.BookingVersion` |
| Frontend: `api/client.ts` (Axios + ProblemDetails → message), `api/hooks.ts`, `components/ui.tsx` kit, route guards in `App.tsx` | `frontend/src` |

## Current data model
```mermaid
erDiagram
  User ||--o{ Booking : makes
  User ||--o{ Location : hosts
  City ||--o{ Location : contains
  Location ||--o{ Resource : contains
  ResourceCategory ||--o{ Resource : classifies
  Resource ||--o{ AvailabilityRule : opens
  Resource ||--o{ Booking : reserved
  Booking ||--o{ Payment : paid_by
  Booking ||--o{ CalendarSyncJob : syncs
  AuditLog }o--|| User : "actor (no FK)"
```

## Current authorization
| Policy | Rule | Used by |
|---|---|---|
| (authenticated) | valid JWT | bookings, `/auth/me` |
| `HostOrAdmin` | role ∈ {Host, Admin} | spaces/buildings write, analytics, all-bookings list |
| `Admin` | role = Admin | users, audit log |
| Ownership checks in services | host owns location; member owns booking (else 404) | `EnsureCanManage`, `BookingService` |
