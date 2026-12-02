using SlotSync.Domain.Enums;

namespace SlotSync.Domain.Entities;

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    // Legacy single role (pre-RBAC). Only read once to migrate users into UserRoles; drop in a later migration (D14).
    public UserRole Role { get; set; } = UserRole.Member;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public List<Booking> Bookings { get; set; } = [];
    public List<Access.UserRoleAssignment> Roles { get; set; } = [];
    public List<Inventory.UserWarehouse> Warehouses { get; set; } = [];
}

public class City
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Country { get; set; } = "";
    public string TimeZoneId { get; set; } = "Asia/Kolkata"; // IANA id; operating hours are in this zone
    public List<Location> Locations { get; set; } = [];
}

// A building / venue run by a Host.
public class Location
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string? Description { get; set; }
    public int CityId { get; set; }
    public City City { get; set; } = null!;
    public Guid HostId { get; set; }
    public User Host { get; set; } = null!;
    public bool IsActive { get; set; } = true;
    public List<Resource> Resources { get; set; } = [];
}

public class ResourceCategory
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

// Owned by Resource: stored as columns on the Resources table (no separate table / join).
public class BookingPolicy
{
    public int BufferMinutes { get; set; } = 15;
    public int MinDurationMinutes { get; set; } = 30;
    public int MaxDurationMinutes { get; set; } = 480;
    public int MaxAdvanceDays { get; set; } = 60;
    public int FreeCancellationHours { get; set; } = 24;
}

public class Resource
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int LocationId { get; set; }
    public Location Location { get; set; } = null!;
    public int CategoryId { get; set; }
    public ResourceCategory Category { get; set; } = null!;
    public int Capacity { get; set; }
    public long HourlyRateMinor { get; set; } // money in paise: integers never have rounding errors
    public string Currency { get; set; } = "INR";
    public string? Amenities { get; set; } // comma separated, e.g. "Projector,Whiteboard"
    public string? ImageUrl { get; set; }
    public bool IsActive { get; set; } = true;
    public BookingPolicy Policy { get; set; } = new();

    // Concurrency token: every booking insert changes it, so two concurrent inserts
    // for the same resource cannot both commit (see BookingService.CreateAsync).
    public Guid BookingVersion { get; set; } = Guid.NewGuid();

    public List<AvailabilityRule> AvailabilityRules { get; set; } = [];
    public List<Booking> Bookings { get; set; } = [];
}

// "Open Monday 08:00-20:00" in the city's local time.
public class AvailabilityRule
{
    public int Id { get; set; }
    public int ResourceId { get; set; }
    public DayOfWeek DayOfWeek { get; set; }
    public TimeOnly OpenTime { get; set; }
    public TimeOnly CloseTime { get; set; }
}

public class Booking
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int ResourceId { get; set; }
    public Resource Resource { get; set; } = null!;
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public int DurationMinutes { get; set; } // denormalized so analytics can SUM it on any database
    public int Attendees { get; set; } = 1;
    public string? Purpose { get; set; }
    public BookingStatus Status { get; set; } = BookingStatus.Pending;
    public long AmountMinor { get; set; }
    public string Currency { get; set; } = "INR";
    public DateTime? HoldExpiresUtc { get; set; } // a Pending booking blocks the slot only until this time
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public List<Payment> Payments { get; set; } = [];
}

public class Payment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookingId { get; set; }
    public Booking Booking { get; set; } = null!;
    public long AmountMinor { get; set; }
    public string Currency { get; set; } = "INR";
    public PaymentStatus Status { get; set; } = PaymentStatus.Pending;
    public string Provider { get; set; } = "";
    public string? ProviderReference { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public string? FailureReason { get; set; }
    public long RefundedAmountMinor { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public class AuditLog
{
    public long Id { get; set; }
    public Guid? UserId { get; set; }
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string EntityId { get; set; } = "";
    public string? Details { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

// One counter per document prefix and year: PO-2026-000042. Incremented inside the caller's transaction.
public class DocumentSequence
{
    public string Prefix { get; set; } = "";
    public int Year { get; set; }
    public int NextValue { get; set; } = 1;
}

// Outbox row: written in the same transaction as the booking, processed later by a worker.
public class CalendarSyncJob
{
    public long Id { get; set; }
    public Guid BookingId { get; set; }
    public CalendarSyncOperation Operation { get; set; }
    public CalendarSyncStatus Status { get; set; } = CalendarSyncStatus.Pending;
    public int Attempts { get; set; }
    public string? ExternalEventId { get; set; }
    public string? LastError { get; set; }
    public DateTime NextAttemptUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
