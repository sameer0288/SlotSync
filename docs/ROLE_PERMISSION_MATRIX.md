# Role & permission matrix (proposed)

Enforced on the **backend** with `[RequirePermission(...)]`; the frontend only hides what the API would refuse.
`W` = only in warehouses assigned to the user (`UserWarehouses`). ✓ = everywhere.

## Permissions
| Area | Permissions |
|---|---|
| Dashboard | `dashboard.view`, `reports.view` |
| Products | `products.view`, `products.manage` |
| Inventory | `inventory.view`, `inventory.move` (stock in/out), `inventory.adjust` (request), `inventory.approve` (approve adjustments), `inventory.transfer`, `inventory.reconcile` |
| Warehouses | `warehouse.view`, `warehouse.manage` |
| Purchasing | `suppliers.manage`, `purchase.view`, `purchase.create`, `purchase.approve`, `goods_receipt.create` |
| Sales | `customers.manage`, `sales.view`, `sales.create`, `sales.approve` |
| Logistics | `shipment.view`, `shipment.dispatch`, `shipment.update_status` |
| Returns | `returns.view`, `returns.manage`, `returns.inspect` |
| Finance | `invoice.view`, `invoice.manage`, `payment.record` |
| Admin | `users.manage`, `roles.manage`, `audit.view`, `config.manage` |
| Transport (TMS, M10+) | `fleet.view`, `fleet.manage`, `trip.view`, `trip.plan`, `trip.dispatch`, `trip.update_stop`, `pod.capture`, `transport.reports` — two extra roles, **Transport Manager** and **Driver** (own trips only); see [TMS_PLAN.md](TMS_PLAN.md#4-roles-and-permissions-added-to-role_permission_matrix) |
| Workspace (existing) | `workspace.book`, `workspace.host`, `workspace.analytics` |

## Matrix
| Permission | Super Admin | Org Admin | Warehouse Mgr | Inventory Mgr | Purchase Mgr | Sales Mgr | Finance Mgr | Staff | Workspace Host | Member |
|---|---|---|---|---|---|---|---|---|---|---|
| dashboard.view / reports.view | ✓ | ✓ | W | W | ✓ | ✓ | ✓ | W (dashboard) | | |
| products.view | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | | |
| products.manage | ✓ | ✓ | | ✓ | | | | | | |
| inventory.view | ✓ | ✓ | W | W | ✓ | ✓ | | W | | |
| inventory.move | ✓ | ✓ | W | W | | | | W | | |
| inventory.adjust | ✓ | ✓ | W | W | | | | | | |
| inventory.approve | ✓ | ✓ | W | | | | | | | |
| inventory.transfer | ✓ | ✓ | W | W | | | | | | |
| inventory.reconcile | ✓ | ✓ | W | W | | | | | | |
| warehouse.view | ✓ | ✓ | W | W | ✓ | ✓ | | W | | |
| warehouse.manage | ✓ | ✓ | | | | | | | | |
| suppliers.manage | ✓ | ✓ | | | ✓ | | | | | |
| purchase.view / purchase.create | ✓ | ✓ | W (view) | | ✓ | | ✓ (view) | | | |
| purchase.approve | ✓ | ✓ | W | | ✓ | | | | | |
| goods_receipt.create | ✓ | ✓ | W | | ✓ | | | W | | |
| customers.manage | ✓ | ✓ | | | | ✓ | | | | |
| sales.view / sales.create | ✓ | ✓ | W (view) | | | ✓ | ✓ (view) | | | |
| sales.approve | ✓ | ✓ | | | | ✓ | | | | |
| shipment.view | ✓ | ✓ | W | | | ✓ | | W | | |
| shipment.dispatch | ✓ | ✓ | W | | | | | | | |
| shipment.update_status | ✓ | ✓ | W | | | | | W | | |
| returns.view / returns.manage | ✓ | ✓ | W | | ✓ (supplier) | ✓ (customer) | | | | |
| returns.inspect | ✓ | ✓ | W | W | | | | | | |
| invoice.view | ✓ | ✓ | | | ✓ | ✓ | ✓ | | | |
| invoice.manage / payment.record | ✓ | ✓ | | | | | ✓ | | | |
| users.manage / roles.manage | ✓ | ✓ ¹ | | | | | | | | |
| audit.view / config.manage | ✓ | ✓ (audit) | | | | | | | | |
| workspace.book | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| workspace.host / workspace.analytics | ✓ | | | | | | | | ✓ | |

¹ **Privilege-escalation guard:** a user may only assign roles whose permission set is a subset of their own, can never edit their own roles, and only Super Admin can assign Super Admin. Enforced in `UserService`, covered by tests.

## Rules
- Segregation of duties: the user who **requests** a stock adjustment cannot **approve** it; the creator of a PO cannot approve it if the amount is above `Configuration.PoSelfApprovalLimit`.
- Warehouse scope (`W`) is applied inside queries (`WHERE WarehouseId IN @assigned`), not only by hiding menu items. Out-of-scope documents return 404.
- Disabled users: the cached permission lookup returns nothing ⇒ next request is 401 within ≤ 60 s.
