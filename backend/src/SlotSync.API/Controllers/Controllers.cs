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
