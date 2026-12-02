namespace SlotSync.Domain.Access;

public class Role
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public bool IsSystem { get; set; } // defined in code (SystemRoles); read-only in the admin UI
    public List<RolePermission> Permissions { get; set; } = [];
}

public class Permission
{
    public int Id { get; set; }
    public string Code { get; set; } = "";   // "inventory.adjust"
    public string Module { get; set; } = ""; // "Inventory"
    public string Description { get; set; } = "";
}

public class RolePermission
{
    public int RoleId { get; set; }
    public int PermissionId { get; set; }
    public Permission Permission { get; set; } = null!;
}

public class UserRoleAssignment
{
    public Guid UserId { get; set; }
    public int RoleId { get; set; }
    public Role Role { get; set; } = null!;
}

/// <summary>
/// Every permission the platform knows, as constants so code says [RequirePermission(Permissions.InventoryAdjust)]
/// and a typo is a compile error. Synced into the Permissions table at startup.
/// </summary>
public static class Permissions
{
    // Workspace (existing booking product)
    public const string WorkspaceBook = "workspace.book";
    public const string WorkspaceHost = "workspace.host";   // manage OWN buildings/spaces, see own reservations + analytics
    public const string WorkspaceAdmin = "workspace.admin"; // manage ALL buildings/spaces, platform-wide analytics

    // Dashboard
    public const string DashboardView = "dashboard.view";
    public const string ReportsView = "reports.view";

    // Inventory / warehouse (modules arrive in M3+)
    public const string ProductsView = "products.view";
    public const string ProductsManage = "products.manage";
    public const string InventoryView = "inventory.view";
    public const string InventoryMove = "inventory.move";
    public const string InventoryAdjust = "inventory.adjust";
    public const string InventoryApprove = "inventory.approve";
    public const string InventoryTransfer = "inventory.transfer";
    public const string InventoryReconcile = "inventory.reconcile";
    public const string WarehouseView = "warehouse.view";
    public const string WarehouseManage = "warehouse.manage";
    public const string WarehouseAll = "warehouse.all"; // not limited to assigned warehouses

    // Inbound / outbound / returns
    public const string SuppliersManage = "suppliers.manage";
    public const string PurchaseView = "purchase.view";
    public const string PurchaseCreate = "purchase.create";
    public const string PurchaseApprove = "purchase.approve";
    public const string GoodsReceiptCreate = "goods_receipt.create";
    public const string CustomersManage = "customers.manage";
    public const string SalesView = "sales.view";
    public const string SalesCreate = "sales.create";
    public const string SalesApprove = "sales.approve";
    public const string ShipmentView = "shipment.view";
    public const string ShipmentDispatch = "shipment.dispatch";
    public const string ShipmentUpdateStatus = "shipment.update_status";
    public const string ReturnsView = "returns.view";
    public const string ReturnsManage = "returns.manage";
    public const string ReturnsInspect = "returns.inspect";

    // Finance
    public const string InvoiceView = "invoice.view";
    public const string InvoiceManage = "invoice.manage";
    public const string PaymentRecord = "payment.record";

    // Transport (TMS, M10+)
    public const string FleetView = "fleet.view";
    public const string FleetManage = "fleet.manage";
    public const string TripView = "trip.view";
    public const string TripPlan = "trip.plan";
    public const string TripDispatch = "trip.dispatch";
    public const string TripUpdateStop = "trip.update_stop";
    public const string PodCapture = "pod.capture";
    public const string TransportReports = "transport.reports";

    // Administration
    public const string UsersManage = "users.manage";
    public const string RolesManage = "roles.manage";
    public const string AuditView = "audit.view";
    public const string ConfigManage = "config.manage";

    public static readonly IReadOnlyList<(string Code, string Module, string Description)> All =
    [
        (WorkspaceBook, "Workspace", "Book rooms and desks"),
        (WorkspaceHost, "Workspace", "List and manage own buildings and spaces"),
        (WorkspaceAdmin, "Workspace", "Manage all buildings, spaces and workspace analytics"),
        (DashboardView, "Dashboard", "View the operations dashboard"),
        (ReportsView, "Dashboard", "View reports and analytics"),
        (ProductsView, "Inventory", "View products"),
        (ProductsManage, "Inventory", "Create and edit products and categories"),
        (InventoryView, "Inventory", "View stock levels and movements"),
        (InventoryMove, "Inventory", "Record stock in and stock out"),
        (InventoryAdjust, "Inventory", "Request stock adjustments"),
        (InventoryApprove, "Inventory", "Approve stock adjustments"),
        (InventoryTransfer, "Inventory", "Transfer stock between warehouses"),
        (InventoryReconcile, "Inventory", "Run stock counts and reconciliation"),
        (WarehouseView, "Warehouses", "View warehouses and locations"),
        (WarehouseManage, "Warehouses", "Create and configure warehouses and locations"),
        (WarehouseAll, "Warehouses", "Access every warehouse, not only assigned ones"),
        (SuppliersManage, "Inbound", "Manage suppliers"),
        (PurchaseView, "Inbound", "View purchase orders"),
        (PurchaseCreate, "Inbound", "Create purchase orders"),
        (PurchaseApprove, "Inbound", "Approve purchase orders"),
        (GoodsReceiptCreate, "Inbound", "Receive goods against purchase orders"),
        (CustomersManage, "Outbound", "Manage customers"),
        (SalesView, "Outbound", "View sales orders"),
        (SalesCreate, "Outbound", "Create sales orders"),
        (SalesApprove, "Outbound", "Approve sales orders"),
        (ShipmentView, "Outbound", "View shipments"),
        (ShipmentDispatch, "Outbound", "Create and dispatch shipments"),
        (ShipmentUpdateStatus, "Outbound", "Update shipment status"),
        (ReturnsView, "Returns", "View returns"),
        (ReturnsManage, "Returns", "Create and process returns"),
        (ReturnsInspect, "Returns", "Inspect returned goods"),
        (InvoiceView, "Finance", "View invoices"),
        (InvoiceManage, "Finance", "Create and manage invoices"),
        (PaymentRecord, "Finance", "Record payments"),
        (FleetView, "Transport", "View carriers, vehicles and drivers"),
        (FleetManage, "Transport", "Manage carriers, vehicles, drivers and rate cards"),
        (TripView, "Transport", "View trips"),
        (TripPlan, "Transport", "Plan trips"),
        (TripDispatch, "Transport", "Dispatch trips"),
        (TripUpdateStop, "Transport", "Update stops on own trips"),
        (PodCapture, "Transport", "Capture proof of delivery"),
        (TransportReports, "Transport", "View transport reports and costs"),
        (UsersManage, "Administration", "Manage users and their roles"),
        (RolesManage, "Administration", "Create and edit custom roles"),
        (AuditView, "Administration", "View the audit log"),
        (ConfigManage, "Administration", "Change system configuration"),
    ];
}

/// <summary>Built-in roles (docs/ROLE_PERMISSION_MATRIX.md). Their permissions are reset from this list on every startup.</summary>
public static class SystemRoles
{
    public const string SuperAdmin = "Super Admin";
    public const string OrgAdmin = "Organization Admin";
    public const string WarehouseManager = "Warehouse Manager";
    public const string InventoryManager = "Inventory Manager";
    public const string PurchaseManager = "Purchase Manager";
    public const string SalesManager = "Sales Manager";
    public const string FinanceManager = "Finance Manager";
    public const string Staff = "Staff";
    public const string TransportManager = "Transport Manager";
    public const string Driver = "Driver";
    public const string WorkspaceHost = "Workspace Host";
    public const string Member = "Member";

    private static string[] Every() => Permissions.All.Select(p => p.Code).ToArray();

    public static readonly IReadOnlyList<(string Name, string Description, string[] Permissions)> All =
    [
        (SuperAdmin, "Full access to the whole platform", Every()),
        (OrgAdmin, "Runs the organization: users, warehouses, rules, all operations", Every()
            .Except([Permissions.ConfigManage, Permissions.WorkspaceAdmin, Permissions.WorkspaceHost]).ToArray()),
        (WarehouseManager, "Runs assigned warehouses: approvals, receiving, dispatch", [
            Permissions.WorkspaceBook, Permissions.DashboardView, Permissions.ReportsView, Permissions.ProductsView,
            Permissions.InventoryView, Permissions.InventoryMove, Permissions.InventoryAdjust, Permissions.InventoryApprove,
            Permissions.InventoryTransfer, Permissions.InventoryReconcile, Permissions.WarehouseView,
            Permissions.PurchaseView, Permissions.PurchaseApprove, Permissions.GoodsReceiptCreate, Permissions.SalesView,
            Permissions.ShipmentView, Permissions.ShipmentDispatch, Permissions.ShipmentUpdateStatus,
            Permissions.ReturnsView, Permissions.ReturnsManage, Permissions.ReturnsInspect, Permissions.TripView, Permissions.TripDispatch]),
        (InventoryManager, "Products, stock records, movements and counts", [
            Permissions.WorkspaceBook, Permissions.DashboardView, Permissions.ReportsView, Permissions.ProductsView,
            Permissions.ProductsManage, Permissions.InventoryView, Permissions.InventoryMove, Permissions.InventoryAdjust,
            Permissions.InventoryTransfer, Permissions.InventoryReconcile, Permissions.WarehouseView, Permissions.ReturnsInspect]),
        (PurchaseManager, "Suppliers, purchase orders and receiving", [
            Permissions.WorkspaceBook, Permissions.DashboardView, Permissions.ReportsView, Permissions.ProductsView,
            Permissions.InventoryView, Permissions.WarehouseView, Permissions.WarehouseAll, Permissions.SuppliersManage, Permissions.PurchaseView,
            Permissions.PurchaseCreate, Permissions.PurchaseApprove, Permissions.GoodsReceiptCreate,
            Permissions.ReturnsView, Permissions.ReturnsManage, Permissions.InvoiceView]),
        (SalesManager, "Customers, sales orders, fulfilment and customer returns", [
            Permissions.WorkspaceBook, Permissions.DashboardView, Permissions.ReportsView, Permissions.ProductsView,
            Permissions.InventoryView, Permissions.WarehouseView, Permissions.WarehouseAll, Permissions.CustomersManage, Permissions.SalesView,
            Permissions.SalesCreate, Permissions.SalesApprove, Permissions.ShipmentView,
            Permissions.ReturnsView, Permissions.ReturnsManage, Permissions.InvoiceView]),
        (FinanceManager, "Invoices, payments and outstanding balances", [
            Permissions.WorkspaceBook, Permissions.DashboardView, Permissions.ReportsView, Permissions.ProductsView,
            Permissions.WarehouseAll, Permissions.PurchaseView, Permissions.SalesView, Permissions.InvoiceView, Permissions.InvoiceManage,
            Permissions.PaymentRecord, Permissions.TransportReports]),
        (Staff, "Warehouse operator: assigned stock movements and shipment updates", [
            Permissions.WorkspaceBook, Permissions.DashboardView, Permissions.ProductsView, Permissions.InventoryView,
            Permissions.InventoryMove, Permissions.WarehouseView, Permissions.GoodsReceiptCreate,
            Permissions.ShipmentView, Permissions.ShipmentUpdateStatus]),
        (TransportManager, "Fleet, trips and transport cost", [
            Permissions.WorkspaceBook, Permissions.DashboardView, Permissions.ReportsView, Permissions.WarehouseView, Permissions.WarehouseAll,
            Permissions.ShipmentView, Permissions.FleetView, Permissions.FleetManage, Permissions.TripView,
            Permissions.TripPlan, Permissions.TripDispatch, Permissions.TransportReports]),
        (Driver, "Own trips only: stop updates and proof of delivery", [
            Permissions.WorkspaceBook, Permissions.TripView, Permissions.TripUpdateStop, Permissions.PodCapture]),
        (WorkspaceHost, "Lists own buildings and spaces on the workspace marketplace", [
            Permissions.WorkspaceBook, Permissions.WorkspaceHost]),
        (Member, "Books rooms and desks", [Permissions.WorkspaceBook]),
    ];
}
