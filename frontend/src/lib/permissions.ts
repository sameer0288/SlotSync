// Mirrors SlotSync.Domain.Access.Permissions. The API is the authority; these only decide what the UI shows.
export const P = {
  WorkspaceBook: 'workspace.book',
  WorkspaceHost: 'workspace.host',
  WorkspaceAdmin: 'workspace.admin',
  UsersManage: 'users.manage',
  RolesManage: 'roles.manage',
  AuditView: 'audit.view',
  ProductsView: 'products.view',
  ProductsManage: 'products.manage',
  WarehouseView: 'warehouse.view',
  WarehouseManage: 'warehouse.manage',
  WarehouseAll: 'warehouse.all',
  InventoryView: 'inventory.view',
  InventoryMove: 'inventory.move',
  InventoryAdjust: 'inventory.adjust',
  InventoryApprove: 'inventory.approve',
  InventoryTransfer: 'inventory.transfer',
  InventoryReconcile: 'inventory.reconcile',
} as const

// Pages for hosting / workspace analytics: own buildings (host) or all of them (admin).
export const HOSTING: string[] = [P.WorkspaceHost, P.WorkspaceAdmin]
