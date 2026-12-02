# TMS (Transport Management) plan — Milestones M10–M12

Status: **Planned, not implemented.** Builds on Logistics shipments (M6); nothing here exists in code yet.

## 1. Boundary with Logistics
Logistics owns the **Shipment** (what is sent, to whom, its status). TMS owns **how it moves**: a **Trip** carries one or more shipments on one vehicle with one driver, visiting ordered **stops**. A shipment's status is driven by its trip stop (stop Delivered ⇒ shipment Delivered), so there is one source of truth per fact.

```mermaid
flowchart LR
  SO[Sales order] --> SH[Shipment<br/>Packed]
  SH -->|planned onto| TR[Trip<br/>vehicle + driver]
  TR --> S1[Stop 1] --> S2[Stop 2] --> S3[Stop n]
  S2 -->|POD captured| D[Shipment Delivered]
  TR --> C[Trip cost<br/>rate card] --> A[Cost per shipment]
```

## 2. Entities
| Table | Key columns | Constraints |
|---|---|---|
| Carriers | Code, Name, Type (OwnFleet / ThirdParty), Contact, GSTIN?, IsActive | UX(Code) |
| Vehicles | RegistrationNo, CarrierId, Type (Bike, Van, Truck-14ft, Truck-32ft), MaxWeightKg, MaxVolumeM3, HomeWarehouseId, Status (Available, OnTrip, Maintenance, Retired), RowVersion | UX(RegistrationNo) |
| Drivers | UserId? (driver login), CarrierId, Name, Phone, LicenseNo, LicenseExpiry, Status | UX(LicenseNo); license expiry blocks assignment |
| Products (existing) + `WeightKg`, `VolumeM3` | added columns | needed for load capacity |
| Trips | Number (TRP-2026-000001), WarehouseId, VehicleId, DriverId, PlannedStartUtc, ActualStartUtc?, ActualEndUtc?, Status, PlannedDistanceKm, ActualDistanceKm?, TotalWeightKg, TotalVolumeM3, CostTotal, RowVersion | IX(Status, PlannedStartUtc); a vehicle/driver can be on only one active trip (filtered unique index on VehicleId / DriverId where Status in active states) |
| TripStops | TripId, Sequence, ShipmentId, AddressSnapshot, PlannedArrivalUtc, ArrivedUtc?, CompletedUtc?, Status (Pending, Arrived, Delivered, Failed, Skipped), FailureReason? | UX(TripId, Sequence); UX(ShipmentId) where status not Failed |
| ProofOfDelivery | TripStopId, ReceivedBy, ReceivedUtc, PhotoUrl?, Notes, Latitude?, Longitude? | 1:1 with stop |
| TripEvents | TripId, Type (Started, StopArrived, Delivered, Failed, Breakdown, Delay, Completed), Message, CreatedUtc, UserId | append-only history |
| FreightRateCards | CarrierId, VehicleType, BaseCharge, PerKmRate, PerKgRate?, MinCharge, ValidFrom, ValidTo | decimal(18,2); no overlapping validity per carrier+type |
| TripCosts | TripId, Component (Base, Distance, Weight, Toll, Other), Amount | Σ = Trips.CostTotal |

## 3. Workflows and rules
**Trip lifecycle** (Domain `StateMachine`): `Planned → Loading → Dispatched → InProgress → Completed`; `Planned/Loading → Cancelled`; any active → `Exception` → back to InProgress or Cancelled.

| Step | Rule (enforced in backend) |
|---|---|
| Plan trip | Shipments must be `Packed`, same origin warehouse, not on another active trip. Σ weight ≤ vehicle max weight, Σ volume ≤ max volume (409 otherwise). Vehicle `Available`, driver licence valid on trip date. |
| Assign vehicle/driver | Atomic: filtered unique index prevents double-assignment under concurrency (same pattern as bookings). |
| Dispatch | Trip → Dispatched; each shipment → `Dispatched`; vehicle → `OnTrip`. One transaction. |
| Stop delivered | Requires POD (received-by name + time). Shipment → `Delivered`. Idempotent: replaying the same stop update returns the current state. |
| Stop failed | Reason required (customer absent, address issue, refused). Shipment → `Exception`; can be re-planned onto a new trip. |
| Complete trip | All stops Delivered/Failed/Skipped; actual distance entered; cost calculated from the rate card valid on the trip date; vehicle → `Available`. |
| Cost allocation | Trip cost split across shipments by weight share (documented, rounding remainder to the last line). |

## 4. Roles and permissions (added to ROLE_PERMISSION_MATRIX)
| Permission | Who |
|---|---|
| `fleet.view`, `fleet.manage` (carriers, vehicles, drivers, rate cards) | Super/Org Admin, **Transport Manager** |
| `trip.view`, `trip.plan`, `trip.dispatch` | Transport Manager, Warehouse Manager (own warehouse: view + dispatch) |
| `trip.update_stop` (own trips only), `pod.capture` | **Driver** (new role; sees only trips where they are the driver) |
| `transport.reports` | Transport Manager, Finance Manager (cost), Org Admin |

## 5. APIs (planned)
`GET/POST /api/carriers`, `/api/vehicles`, `/api/drivers`, `/api/rate-cards` ·
`GET /api/trips?status=&date=` · `POST /api/trips` (plan) · `POST /api/trips/{id}/dispatch` · `POST /api/trips/{id}/complete` ·
`PATCH /api/trips/{id}/stops/{stopId}` (arrive / deliver / fail, `Idempotency-Key`) · `POST /api/trips/{id}/stops/{stopId}/pod` ·
`GET /api/drivers/me/trips` · `GET /api/dashboard/transport` (on-time %, active trips, fleet utilisation, cost/km).

## 6. UI (planned)
Sidebar section **TRANSPORT**: Trips (board by status), Trip planner (pick packed shipments → vehicle with live weight/volume bar), Fleet (vehicles, drivers), Carriers & rate cards, Driver view (mobile-first: today's stops, big Deliver / Failed buttons, POD form), Transport dashboard.

## 7. Tests (planned)
Unit: trip state machine, capacity check, rate-card cost and allocation rounding, licence-expiry rule. Integration (SQL Server via Testcontainers): concurrent assignment of the same vehicle → exactly one succeeds; dispatch updates trip + shipments + vehicle atomically; POD replay is idempotent; driver cannot update another driver's trip (404).

## 8. Milestones
| # | Delivers |
|---|---|
| M10 | Carriers, vehicles, drivers, product weight/volume, trip planning with capacity check, dispatch |
| M11 | Stops, POD, failed delivery + re-plan, driver mobile view, rate cards + trip cost + allocation |
| M12 | Transport dashboard + reports, docs, seed (fleet of ~15 vehicles, 60 days of trips) |

## 9. Roadmap (not scheduled — no fake features)
Route optimisation (VRP solver, e.g. Google OR-Tools) behind `IRouteOptimizer`; live GPS via driver-app location pings or telematics provider; ETA prediction; carrier API integrations (Delhivery, Blue Dart, Shiprocket) behind `ICarrierGateway` with webhooks for tracking events; GST e-way bill generation; fuel and maintenance logs.
