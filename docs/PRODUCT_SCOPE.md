# Product scope: Workspace + WMS + Logistics + TMS

Status legend: ✅ Implemented · 🟡 Planned in a milestone · ⬜ Roadmap (not scheduled) · ❌ Out of scope

SlotSync is planned as **one operations platform with four modules** sharing users, RBAC, audit, document numbering and the UI shell.

```mermaid
flowchart LR
  WS[Workspace<br/>rooms, desks, bookings] --- CORE
  WMS[WMS<br/>what is in the warehouse] --- CORE
  LOG[Logistics / Order fulfilment<br/>what leaves and arrives] --- CORE
  TMS[TMS<br/>how it travels] --- CORE
  CORE[(Shared core<br/>users, RBAC, audit,<br/>numbering, finance)]
  WMS -->|dispatch order| LOG -->|load| TMS -->|delivered / POD| LOG -->|invoice| FIN[Finance]
```

## What each module answers
| Module | Question it answers | Owns |
|---|---|---|
| **Workspace** | "Can I book Room A at 10:00?" | spaces, availability, bookings, payments |
| **WMS** (Warehouse Management) | "How many units are in which bin, and who moved them?" | products, warehouses/bins, balances, ledger, adjustments, transfers, counts, receiving, picking/packing |
| **Logistics** (order-to-delivery flow) | "Which orders must ship, and what state is each shipment in?" | purchase/sales orders, shipments + status lifecycle, returns, delivery tracking |
| **TMS** (Transport Management) | "Which truck and driver carries it, on what route, at what cost, and can we prove delivery?" | carriers, vehicles, drivers, routes, trips/loads, freight rates and cost, proof of delivery, transport exceptions |

## Feature coverage
| Capability | Module | Status | Where |
|---|---|---|---|
| Hourly space booking, slot finder, payments, analytics | Workspace | ✅ | existing |
| Products, categories, SKU/barcode | WMS | ✅ M3 | IMPLEMENTATION_PLAN |
| Warehouses, zones, bins, capacity | WMS | ✅ M3 | |
| Stock balances + immutable ledger, in/out, reserve | WMS | ✅ M4 (release arrives with sales orders, M6) | |
| Adjustments (approval), transfers, cycle counts/reconciliation | WMS | ✅ M4 | |
| Goods receipt (partial, damaged, missing), putaway to bin | WMS | ✅ M5 (putaway via stock Move) | |
| Picking + packing tasks per sales order | WMS | 🟡 M6 | |
| Batch / expiry tracking (FEFO pick) | WMS | ✅ batches, expiry, FEFO reservation (M4); ⬜ pick lists (M6) | |
| Suppliers, purchase orders, inbound shipments | Logistics | ✅ M5 | |
| Customers, sales orders, dispatch, shipment lifecycle + history | Logistics | 🟡 M6 | |
| Delivery tracking page (status timeline) | Logistics | 🟡 M6 | |
| Customer / supplier returns with inspection | Logistics | 🟡 M7 | |
| Invoices, partial payments, outstanding | Finance | 🟡 M7 | |
| Warehouse dashboard (reference design) | WMS/Logistics | 🟡 M8 | |
| Carriers (own fleet + 3PL), vehicles, drivers | TMS | 🟡 M10 | [TMS_PLAN.md](TMS_PLAN.md) |
| Trips: assign shipments to vehicle + driver, capacity check (weight/volume) | TMS | 🟡 M10 | |
| Routes and multi-stop delivery sequence (manual order) | TMS | 🟡 M10 | |
| Freight rate cards + trip cost + cost per shipment | TMS | 🟡 M11 | |
| Proof of delivery (recipient, time, photo URL, signature-name), failed-delivery reasons | TMS | 🟡 M11 | |
| Driver view (mobile web): my trips, update stop status | TMS | 🟡 M11 | |
| TMS dashboard: on-time %, trips today, fleet utilisation, cost/km | TMS | 🟡 M12 | |
| Route optimisation (VRP), live GPS tracking, ETA prediction | TMS | ⬜ roadmap | AI_ROADMAP |
| Real carrier APIs (Delhivery, Blue Dart, Shiprocket), e-way bill (GST) | TMS | ⬜ roadmap | INTEGRATIONS |
| Multi-tenancy (many companies) | Core | ⬜ roadmap | TECHNICAL_DECISIONS D2 |
| Native driver mobile app, offline mode | TMS | ❌ | responsive web only |
