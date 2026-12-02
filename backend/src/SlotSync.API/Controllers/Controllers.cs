using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using SlotSync.API.Infrastructure;
using SlotSync.Application.Access;
using SlotSync.Application.Analytics;
using SlotSync.Application.Auth;
using SlotSync.Application.Availability;
using SlotSync.Application.Bookings;
using SlotSync.Application.Catalog;
using SlotSync.Application.Inventory;
using SlotSync.Application.Common;
using SlotSync.Application.Payments;
using SlotSync.Application.Resources;
using SlotSync.Application.Users;
using SlotSync.Domain.Access;
using SlotSync.Infrastructure.Integrations;

namespace SlotSync.API.Controllers;

// Controllers are thin: HTTP in -> call a service -> HTTP out. Business logic lives in Application.
// [ApiController] automatically returns 400 with details when DataAnnotations validation fails.

[ApiController, Route("api/auth"), EnableRateLimiting("auth")]
public class AuthController(AuthService auth) : ControllerBase
{
    [HttpPost("register")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await auth.RegisterAsync(request, ct));

    [HttpPost("login")]
    public Task<AuthResponse> Login(LoginRequest request, CancellationToken ct) => auth.LoginAsync(request, ct);

    // JWTs are stateless, so "logout" = the client deletes its token. Tokens are short-lived (2h) to limit exposure.
    [Authorize, HttpGet("me"), DisableRateLimiting]
    public Task<MeDto> Me(CancellationToken ct) => auth.MeAsync(ct);
}

[ApiController, Route("api")]
public class CatalogController(CatalogService catalog) : ControllerBase
{
    [HttpGet("cities")]
    public Task<List<CityDto>> Cities(CancellationToken ct) => catalog.CitiesAsync(ct);

    [HttpGet("categories")]
    public Task<List<CategoryDto>> Categories(CancellationToken ct) => catalog.CategoriesAsync(ct);

    [HttpGet("locations")]
    public Task<List<LocationDto>> Locations([FromQuery] int? cityId, CancellationToken ct) => catalog.LocationsAsync(cityId, false, ct);

    [RequirePermission(Permissions.WorkspaceHost, Permissions.WorkspaceAdmin), HttpGet("locations/mine")]
    public Task<List<LocationDto>> MyLocations(CancellationToken ct) => catalog.LocationsAsync(null, true, ct);

    [RequirePermission(Permissions.WorkspaceHost, Permissions.WorkspaceAdmin), HttpPost("locations")]
    public async Task<ActionResult<LocationDto>> CreateLocation(SaveLocationRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await catalog.CreateLocationAsync(request, ct));

    [RequirePermission(Permissions.WorkspaceHost, Permissions.WorkspaceAdmin), HttpPut("locations/{id:int}")]
    public Task<LocationDto> UpdateLocation(int id, SaveLocationRequest request, CancellationToken ct) =>
        catalog.UpdateLocationAsync(id, request, ct);
}

[ApiController, Route("api/resources")]
public class ResourcesController(ResourceService resources) : ControllerBase
{
    // Public: anyone can browse the marketplace.
    [HttpGet]
    public Task<PagedResult<ResourceListItemDto>> Search([FromQuery] ResourceQuery query, CancellationToken ct) =>
        resources.SearchAsync(query with { Mine = false }, ct);

    [RequirePermission(Permissions.WorkspaceHost, Permissions.WorkspaceAdmin), HttpGet("mine")]
    public Task<PagedResult<ResourceListItemDto>> Mine([FromQuery] ResourceQuery query, CancellationToken ct) =>
        resources.SearchAsync(query with { Mine = true }, ct);

    [HttpGet("{id:int}")]
    public Task<ResourceDetailDto> Get(int id, CancellationToken ct) => resources.GetAsync(id, ct);

    [HttpGet("{id:int}/schedule")]
    public Task<List<BusyBlockDto>> Schedule(int id, [FromQuery] DateTime fromUtc, [FromQuery] DateTime toUtc, CancellationToken ct) =>
        resources.ScheduleAsync(id, fromUtc, toUtc, ct);

    [RequirePermission(Permissions.WorkspaceHost, Permissions.WorkspaceAdmin), HttpPost]
    public async Task<ActionResult<ResourceDetailDto>> Create(SaveResourceRequest request, CancellationToken ct)
    {
        var created = await resources.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created); // 201 + Location header
    }

    [RequirePermission(Permissions.WorkspaceHost, Permissions.WorkspaceAdmin), HttpPut("{id:int}")]
    public Task<ResourceDetailDto> Update(int id, SaveResourceRequest request, CancellationToken ct) => resources.UpdateAsync(id, request, ct);

    [RequirePermission(Permissions.WorkspaceHost, Permissions.WorkspaceAdmin), HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await resources.DeactivateAsync(id, ct);
        return NoContent();
    }
}

[ApiController, Route("api/availability")]
public class AvailabilityController(AvailabilityService availability) : ControllerBase
{
    // GET because it only reads: /api/availability?resourceId=3&date=2026-12-02
    [HttpGet]
    public Task<DayAvailabilityDto> ForResource([FromQuery] int resourceId, [FromQuery] DateOnly date, CancellationToken ct) =>
        availability.ForResourceAsync(resourceId, date, ct);

    // POST because the search has many optional criteria (a body is cleaner than a long query string).
    [HttpPost("search")]
    public Task<List<ResourceSlotsDto>> Search(AvailabilitySearchRequest request, CancellationToken ct) =>
        availability.SearchAsync(request, ct);
}

[ApiController, Route("api/bookings"), Authorize]
public class BookingsController(BookingService bookings, PaymentService payments) : ControllerBase
{
    [RequirePermission(Permissions.WorkspaceHost, Permissions.WorkspaceAdmin), HttpGet]
    public Task<PagedResult<BookingDto>> List([FromQuery] BookingQuery query, CancellationToken ct) => bookings.ListAsync(query, ct);

    [HttpGet("my")]
    public Task<PagedResult<BookingDto>> Mine([FromQuery] BookingQuery query, CancellationToken ct) => bookings.MineAsync(query, ct);

    [HttpGet("{id:guid}")]
    public Task<BookingDto> Get(Guid id, CancellationToken ct) => bookings.GetAsync(id, ct);

    // Creates a Pending booking that holds the slot for 15 minutes until paid. 409 if the slot is taken.
    [HttpPost, EnableRateLimiting("writes")]
    public async Task<ActionResult<BookingDto>> Create(CreateBookingRequest request, CancellationToken ct)
    {
        var created = await bookings.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}"), EnableRateLimiting("writes")]
    public Task<BookingDto> Update(Guid id, UpdateBookingRequest request, CancellationToken ct) => bookings.UpdateAsync(id, request, ct);

    // DELETE = cancel. The row is kept (status Cancelled) for history, refunds and analytics.
    [HttpDelete("{id:guid}")]
    public Task<BookingDto> Cancel(Guid id, CancellationToken ct) => bookings.CancelAsync(id, ct);

    [HttpPost("{id:guid}/pay"), EnableRateLimiting("writes")]
    public Task<PaymentDto> Pay(Guid id, PayRequest request, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct)
    {
        var key = string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100 ? Guid.NewGuid().ToString("N") : idempotencyKey;
        return payments.PayAsync(id, request, key, ct);
    }

    [HttpGet("{id:guid}/payments")]
    public Task<List<PaymentDto>> Payments(Guid id, CancellationToken ct) => payments.ForBookingAsync(id, ct);
}

[ApiController, Route("api/analytics"), RequirePermission(Permissions.WorkspaceHost, Permissions.WorkspaceAdmin)]
public class AnalyticsController(AnalyticsService analytics) : ControllerBase
{
    [HttpGet("overview")]
    public Task<OverviewDto> Overview([FromQuery] AnalyticsRange range, CancellationToken ct) => analytics.OverviewAsync(range, ct);

    [HttpGet("bookings")]
    public Task<List<DayCountDto>> Bookings([FromQuery] AnalyticsRange range, CancellationToken ct) => analytics.BookingsByDayAsync(range, ct);

    [HttpGet("peak-hours")]
    public Task<List<HourCountDto>> PeakHours([FromQuery] AnalyticsRange range, CancellationToken ct) => analytics.PeakHoursAsync(range, ct);

    [HttpGet("resource-utilization")]
    public Task<List<ResourceUtilizationDto>> Utilization([FromQuery] AnalyticsRange range, CancellationToken ct) =>
        analytics.ResourceUtilizationAsync(range, ct);

    [HttpGet("cities")]
    public Task<List<CityStatsDto>> Cities([FromQuery] AnalyticsRange range, CancellationToken ct) => analytics.ByCityAsync(range, ct);
}

[ApiController, Route("api/users"), RequirePermission(Permissions.UsersManage)]
public class UsersController(UserService users) : ControllerBase
{
    [HttpGet]
    public Task<PagedResult<UserDto>> List([FromQuery] UserQuery query, CancellationToken ct) => users.ListAsync(query, ct);

    // Separate endpoints so each change is audited and guarded on its own.
    [HttpPut("{id:guid}/status")]
    public Task<UserDto> SetStatus(Guid id, SetUserStatusRequest request, CancellationToken ct) => users.SetStatusAsync(id, request, ct);

    [HttpPut("{id:guid}/warehouses")]
    public Task<UserDto> SetWarehouses(Guid id, SetUserWarehousesRequest request, CancellationToken ct) => users.SetWarehousesAsync(id, request, ct);

    [HttpPut("{id:guid}/roles")]
    public Task<UserDto> SetRoles(Guid id, SetUserRolesRequest request, CancellationToken ct) => users.SetRolesAsync(id, request, ct);
}

[ApiController, Route("api/audit-logs"), RequirePermission(Permissions.AuditView)]
public class AuditLogsController(UserService users) : ControllerBase
{
    [HttpGet]
    public Task<PagedResult<AuditLogDto>> List([FromQuery] int page = 1, [FromQuery] int pageSize = 30, CancellationToken ct = default) =>
        users.AuditLogsAsync(page, pageSize, ct);
}

[ApiController, Route("api")]
public class RolesController(RoleService roles) : ControllerBase
{
    // Readable by anyone who manages users (needed to pick roles) or roles.
    [HttpGet("roles"), RequirePermission(Permissions.RolesManage, Permissions.UsersManage)]
    public Task<List<RoleDto>> List(CancellationToken ct) => roles.ListAsync(ct);

    [HttpGet("permissions"), RequirePermission(Permissions.RolesManage, Permissions.UsersManage)]
    public Task<List<PermissionDto>> ListPermissions(CancellationToken ct) => roles.PermissionsAsync(ct);

    [HttpPost("roles"), RequirePermission(Permissions.RolesManage)]
    public async Task<ActionResult<RoleDto>> Create(SaveRoleRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await roles.CreateAsync(request, ct));

    [HttpPut("roles/{id:int}"), RequirePermission(Permissions.RolesManage)]
    public Task<RoleDto> Update(int id, SaveRoleRequest request, CancellationToken ct) => roles.UpdateAsync(id, request, ct);

    [HttpDelete("roles/{id:int}"), RequirePermission(Permissions.RolesManage)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await roles.DeleteAsync(id, ct);
        return NoContent();
    }
}

// ============================ Warehouse module ============================

[ApiController, Route("api/warehouses")]
public class WarehousesController(WarehouseService warehouses) : ControllerBase
{
    [HttpGet, RequirePermission(Permissions.WarehouseView)]
    public Task<List<WarehouseDto>> List([FromQuery] bool includeInactive, CancellationToken ct) => warehouses.ListAsync(includeInactive, ct);

    [HttpGet("{id:int}"), RequirePermission(Permissions.WarehouseView)]
    public Task<WarehouseDto> Get(int id, CancellationToken ct) => warehouses.GetAsync(id, ct);

    [HttpGet("destinations"), RequirePermission(Permissions.InventoryTransfer)]
    public Task<List<WarehouseRef>> Destinations(CancellationToken ct) => warehouses.DestinationsAsync(ct);

    [HttpPost, RequirePermission(Permissions.WarehouseManage)]
    public async Task<ActionResult<WarehouseDto>> Create(SaveWarehouseRequest request, CancellationToken ct)
    {
        var created = await warehouses.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    // No DELETE: warehouses are deactivated (IsActive=false) because stock history references them.
    [HttpPut("{id:int}"), RequirePermission(Permissions.WarehouseManage)]
    public Task<WarehouseDto> Update(int id, SaveWarehouseRequest request, CancellationToken ct) => warehouses.UpdateAsync(id, request, ct);

    [HttpGet("{id:int}/locations"), RequirePermission(Permissions.WarehouseView)]
    public Task<List<WarehouseLocationDto>> Locations(int id, CancellationToken ct) => warehouses.LocationsAsync(id, ct);

    [HttpPost("{id:int}/locations"), RequirePermission(Permissions.WarehouseManage)]
    public async Task<ActionResult<WarehouseLocationDto>> AddLocation(int id, SaveWarehouseLocationRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await warehouses.AddLocationAsync(id, request, ct));

    [HttpPut("{id:int}/locations/{locationId:int}"), RequirePermission(Permissions.WarehouseManage)]
    public Task<WarehouseLocationDto> UpdateLocation(int id, int locationId, SaveWarehouseLocationRequest request, CancellationToken ct) =>
        warehouses.UpdateLocationAsync(id, locationId, request, ct);

    [HttpPost("{id:int}/locations/generate"), RequirePermission(Permissions.WarehouseManage)]
    public Task<List<WarehouseLocationDto>> Generate(int id, GenerateLocationsRequest request, CancellationToken ct) =>
        warehouses.GenerateLocationsAsync(id, request, ct);
}

[ApiController, Route("api")]
public class ProductsController(ProductService products) : ControllerBase
{
    // "/api/categories" already means workspace space types, so product categories get their own path.
    [HttpGet("product-categories"), RequirePermission(Permissions.ProductsView)]
    public Task<List<ProductCategoryDto>> Categories(CancellationToken ct) => products.CategoriesAsync(ct);

    [HttpPost("product-categories"), RequirePermission(Permissions.ProductsManage)]
    public async Task<ActionResult<ProductCategoryDto>> CreateCategory(SaveProductCategoryRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await products.SaveCategoryAsync(null, request, ct));

    [HttpPut("product-categories/{id:int}"), RequirePermission(Permissions.ProductsManage)]
    public Task<ProductCategoryDto> UpdateCategory(int id, SaveProductCategoryRequest request, CancellationToken ct) =>
        products.SaveCategoryAsync(id, request, ct);

    [HttpGet("products"), RequirePermission(Permissions.ProductsView)]
    public Task<PagedResult<ProductDto>> Search([FromQuery] ProductQuery query, CancellationToken ct) => products.SearchAsync(query, ct);

    [HttpGet("products/{id:int}"), RequirePermission(Permissions.ProductsView)]
    public Task<ProductDto> Get(int id, CancellationToken ct) => products.GetAsync(id, ct);

    [HttpPost("products"), RequirePermission(Permissions.ProductsManage)]
    public async Task<ActionResult<ProductDto>> Create(SaveProductRequest request, CancellationToken ct)
    {
        var created = await products.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("products/{id:int}"), RequirePermission(Permissions.ProductsManage)]
    public Task<ProductDto> Update(int id, SaveProductRequest request, CancellationToken ct) => products.UpdateAsync(id, request, ct);

    [HttpDelete("products/{id:int}"), RequirePermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Deactivate(int id, CancellationToken ct)
    {
        await products.DeactivateAsync(id, ct);
        return NoContent();
    }
}

[ApiController, Route("api/inventory")]
public class InventoryController(InventoryService inventory, StockDocumentService docs) : ControllerBase
{
    // ---- stock + history ----
    [HttpGet, RequirePermission(Permissions.InventoryView)]
    public Task<PagedResult<BalanceDto>> Stock([FromQuery] StockQuery query, CancellationToken ct) => inventory.StockAsync(query, ct);

    [HttpGet("products/{productId:int}"), RequirePermission(Permissions.InventoryView)]
    public Task<ProductStockDto> ProductStock(int productId, CancellationToken ct) => inventory.ProductStockAsync(productId, ct);

    [HttpGet("movements"), RequirePermission(Permissions.InventoryView)]
    public Task<PagedResult<MovementDto>> Movements([FromQuery] MovementQuery query, CancellationToken ct) => inventory.MovementsAsync(query, ct);

    // ---- direct operations; Idempotency-Key makes a retried request return the first result instead of moving stock twice ----
    [HttpPost("stock-in"), RequirePermission(Permissions.InventoryMove), EnableRateLimiting("writes")]
    public Task<MovementDto> StockIn(StockInRequest request, [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken ct) =>
        inventory.StockInAsync(request, Key(key), ct);

    [HttpPost("stock-out"), RequirePermission(Permissions.InventoryMove), EnableRateLimiting("writes")]
    public Task<MovementDto> StockOut(StockOutRequest request, [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken ct) =>
        inventory.StockOutAsync(request, Key(key), ct);

    [HttpPost("move"), RequirePermission(Permissions.InventoryMove), EnableRateLimiting("writes")]
    public Task<MovementDto> Move(MoveStockRequest request, [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken ct) =>
        inventory.MoveAsync(request, Key(key), ct);

    private static string? Key(string? k) => string.IsNullOrWhiteSpace(k) || k.Length > 100 ? null : k;

    // ---- adjustments: request (inventory.adjust) -> approve/reject by someone else (inventory.approve) ----
    [HttpGet("adjustments"), RequirePermission(Permissions.InventoryView)]
    public Task<PagedResult<AdjustmentDto>> Adjustments([FromQuery] DocQuery query, CancellationToken ct) => docs.AdjustmentsAsync(query, ct);

    [HttpGet("adjustments/{id:guid}"), RequirePermission(Permissions.InventoryView)]
    public Task<AdjustmentDto> Adjustment(Guid id, CancellationToken ct) => docs.GetAdjustmentAsync(id, ct);

    [HttpPost("adjustments"), RequirePermission(Permissions.InventoryAdjust)]
    public async Task<ActionResult<AdjustmentDto>> CreateAdjustment(CreateAdjustmentRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await docs.CreateAdjustmentAsync(request, ct));

    [HttpPost("adjustments/{id:guid}/approve"), RequirePermission(Permissions.InventoryApprove)]
    public Task<AdjustmentDto> Approve(Guid id, DecisionRequest request, CancellationToken ct) => docs.ApproveAdjustmentAsync(id, request, ct);

    [HttpPost("adjustments/{id:guid}/reject"), RequirePermission(Permissions.InventoryApprove)]
    public Task<AdjustmentDto> Reject(Guid id, DecisionRequest request, CancellationToken ct) => docs.RejectAdjustmentAsync(id, request, ct);

    // ---- transfers between warehouses ----
    [HttpGet("transfers"), RequirePermission(Permissions.InventoryView)]
    public Task<PagedResult<TransferDto>> Transfers([FromQuery] DocQuery query, CancellationToken ct) => docs.TransfersAsync(query, ct);

    [HttpGet("transfers/{id:guid}"), RequirePermission(Permissions.InventoryView)]
    public Task<TransferDto> Transfer(Guid id, CancellationToken ct) => docs.GetTransferAsync(id, ct);

    [HttpPost("transfers"), RequirePermission(Permissions.InventoryTransfer)]
    public async Task<ActionResult<TransferDto>> CreateTransfer(CreateTransferRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await docs.CreateTransferAsync(request, ct));

    [HttpPost("transfers/{id:guid}/dispatch"), RequirePermission(Permissions.InventoryTransfer)]
    public Task<TransferDto> Dispatch(Guid id, CancellationToken ct) => docs.DispatchTransferAsync(id, ct);

    [HttpPost("transfers/{id:guid}/receive"), RequirePermission(Permissions.InventoryTransfer, Permissions.InventoryMove)]
    public Task<TransferDto> Receive(Guid id, ReceiveTransferRequest request, CancellationToken ct) => docs.ReceiveTransferAsync(id, request, ct);

    [HttpPost("transfers/{id:guid}/cancel"), RequirePermission(Permissions.InventoryTransfer)]
    public Task<TransferDto> CancelTransfer(Guid id, CancellationToken ct) => docs.CancelTransferAsync(id, ct);

    // ---- physical counts / reconciliation ----
    [HttpGet("counts"), RequirePermission(Permissions.InventoryView)]
    public Task<PagedResult<CountDto>> Counts([FromQuery] DocQuery query, CancellationToken ct) => docs.CountsAsync(query, ct);

    [HttpGet("counts/{id:guid}"), RequirePermission(Permissions.InventoryView)]
    public Task<CountDto> Count(Guid id, CancellationToken ct) => docs.GetCountAsync(id, ct);

    [HttpPost("counts"), RequirePermission(Permissions.InventoryReconcile)]
    public async Task<ActionResult<CountDto>> CreateCount(CreateCountRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await docs.CreateCountAsync(request, ct));

    [HttpPut("counts/{id:guid}"), RequirePermission(Permissions.InventoryReconcile)]
    public Task<CountDto> UpdateCount(Guid id, UpdateCountRequest request, CancellationToken ct) => docs.UpdateCountAsync(id, request, ct);

    [HttpPost("counts/{id:guid}/post"), RequirePermission(Permissions.InventoryReconcile)]
    public Task<CountDto> PostCount(Guid id, CancellationToken ct) => docs.PostCountAsync(id, ct);

    [HttpPost("counts/{id:guid}/cancel"), RequirePermission(Permissions.InventoryReconcile)]
    public Task<CountDto> CancelCount(Guid id, CancellationToken ct) => docs.CancelCountAsync(id, ct);
}

// ============================ Inbound ============================

[ApiController, Route("api")]
public class PurchasingController(PurchasingService purchasing, ShipmentService shipments) : ControllerBase
{
    // ---- suppliers ----
    [HttpGet("suppliers"), RequirePermission(Permissions.SuppliersManage, Permissions.PurchaseView)]
    public Task<List<SupplierDto>> Suppliers([FromQuery] bool includeInactive, [FromQuery] string? search, CancellationToken ct) =>
        purchasing.SuppliersAsync(includeInactive, search, ct);

    [HttpPost("suppliers"), RequirePermission(Permissions.SuppliersManage)]
    public async Task<ActionResult<SupplierDto>> CreateSupplier(SaveSupplierRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await purchasing.SaveSupplierAsync(null, r, ct));

    [HttpPut("suppliers/{id:int}"), RequirePermission(Permissions.SuppliersManage)]
    public Task<SupplierDto> UpdateSupplier(int id, SaveSupplierRequest r, CancellationToken ct) => purchasing.SaveSupplierAsync(id, r, ct);

    // ---- purchase orders: Draft -> PendingApproval -> Approved -> (Partially)Received; every action checks the PO version ----
    [HttpGet("purchase-orders"), RequirePermission(Permissions.PurchaseView)]
    public Task<PagedResult<PurchaseOrderDto>> Orders([FromQuery] PoQuery q, CancellationToken ct) => purchasing.ListAsync(q, ct);

    [HttpGet("purchase-orders/{id:guid}"), RequirePermission(Permissions.PurchaseView, Permissions.GoodsReceiptCreate)]
    public Task<PurchaseOrderDto> Order(Guid id, CancellationToken ct) => purchasing.GetAsync(id, ct);

    [HttpPost("purchase-orders"), RequirePermission(Permissions.PurchaseCreate)]
    public async Task<ActionResult<PurchaseOrderDto>> CreateOrder(SavePurchaseOrderRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await purchasing.CreateAsync(r, ct));

    [HttpPut("purchase-orders/{id:guid}"), RequirePermission(Permissions.PurchaseCreate)]
    public Task<PurchaseOrderDto> UpdateOrder(Guid id, SavePurchaseOrderRequest r, CancellationToken ct) => purchasing.UpdateAsync(id, r, ct);

    [HttpPost("purchase-orders/{id:guid}/submit"), RequirePermission(Permissions.PurchaseCreate)]
    public Task<PurchaseOrderDto> Submit(Guid id, ReasonRequest r, CancellationToken ct) => purchasing.SubmitAsync(id, r, ct);

    [HttpPost("purchase-orders/{id:guid}/approve"), RequirePermission(Permissions.PurchaseApprove)]
    public Task<PurchaseOrderDto> Approve(Guid id, ReasonRequest r, CancellationToken ct) => purchasing.ApproveAsync(id, r, ct);

    [HttpPost("purchase-orders/{id:guid}/reject"), RequirePermission(Permissions.PurchaseApprove)]
    public Task<PurchaseOrderDto> Reject(Guid id, ReasonRequest r, CancellationToken ct) => purchasing.RejectAsync(id, r, ct);

    [HttpPost("purchase-orders/{id:guid}/cancel"), RequirePermission(Permissions.PurchaseCreate, Permissions.PurchaseApprove)]
    public Task<PurchaseOrderDto> Cancel(Guid id, ReasonRequest r, CancellationToken ct) => purchasing.CancelAsync(id, r, ct);

    [HttpPost("purchase-orders/{id:guid}/close"), RequirePermission(Permissions.PurchaseApprove)]
    public Task<PurchaseOrderDto> Close(Guid id, ReasonRequest r, CancellationToken ct) => purchasing.CloseAsync(id, r, ct);

    // ---- goods receipt notes ----
    [HttpGet("goods-receipts"), RequirePermission(Permissions.PurchaseView, Permissions.GoodsReceiptCreate)]
    public Task<PagedResult<GoodsReceiptDto>> Receipts([FromQuery] Guid? purchaseOrderId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        purchasing.ReceiptsAsync(purchaseOrderId, page, pageSize, ct);

    [HttpGet("goods-receipts/{id:guid}"), RequirePermission(Permissions.PurchaseView, Permissions.GoodsReceiptCreate)]
    public Task<GoodsReceiptDto> Receipt(Guid id, CancellationToken ct) => purchasing.GetReceiptAsync(id, ct);

    [HttpPost("goods-receipts"), RequirePermission(Permissions.GoodsReceiptCreate), EnableRateLimiting("writes")]
    public async Task<ActionResult<GoodsReceiptDto>> Receive(CreateGoodsReceiptRequest r, [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await purchasing.ReceiveAsync(r, string.IsNullOrWhiteSpace(key) || key.Length > 100 ? null : key, ct));

    // ---- shipments (inbound now, outbound in M6) ----
    [HttpGet("shipments"), RequirePermission(Permissions.ShipmentView, Permissions.PurchaseView)]
    public Task<PagedResult<ShipmentDto>> Shipments([FromQuery] ShipmentQuery q, CancellationToken ct) => shipments.ListAsync(q, ct);

    [HttpGet("shipments/{id:guid}"), RequirePermission(Permissions.ShipmentView, Permissions.PurchaseView)]
    public Task<ShipmentDto> Shipment(Guid id, CancellationToken ct) => shipments.GetAsync(id, ct);

    [HttpPost("purchase-orders/{id:guid}/shipments"), RequirePermission(Permissions.PurchaseCreate, Permissions.GoodsReceiptCreate)]
    public async Task<ActionResult<ShipmentDto>> CreateInbound(Guid id, CreateInboundShipmentRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await shipments.CreateInboundAsync(id, r, ct));

    [HttpPatch("shipments/{id:guid}/status"), RequirePermission(Permissions.ShipmentUpdateStatus, Permissions.PurchaseCreate)]
    public Task<ShipmentDto> UpdateShipmentStatus(Guid id, ShipmentStatusRequest r, CancellationToken ct) => shipments.UpdateStatusAsync(id, r, ct);
}

public record CalendarWebhook(string ExternalEventId, string EventType);

// Receives change notifications from the (simulated) calendar provider. Real providers sign their
// webhooks; here a shared secret header stands in for that signature check.
[ApiController, Route("api/integrations/calendar")]
public class CalendarWebhookController(IOptions<CalendarOptions> options, IAppDbContext db, TimeProvider clock,
    ILogger<CalendarWebhookController> logger) : ControllerBase
{
    [HttpPost("webhook")]
    public async Task<IActionResult> Webhook(CalendarWebhook body, [FromHeader(Name = "X-Webhook-Secret")] string? secret, CancellationToken ct)
    {
        var expected = options.Value.WebhookSecret;
        if (string.IsNullOrEmpty(expected) || secret is null ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(expected)))
        {
            logger.LogWarning("Calendar webhook rejected: bad secret from {Ip}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized();
        }

        db.Audit(null, $"calendar.webhook.{body.EventType}", "CalendarEvent", body.ExternalEventId, clock.UtcNow());
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Calendar webhook {EventType} for {EventId}", body.EventType, body.ExternalEventId);
        return Accepted();
    }
}
