using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SlotSync.Application.Common;
using SlotSync.Domain.Access;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Enums;
using SlotSync.Domain.Rules;

namespace SlotSync.Infrastructure.Persistence;

/// <summary>
/// Deterministic demo data (Random seed 42 = same data every run):
/// 6 cities, 12 buildings, 36 spaces, 100 users, ~24k bookings over the last 180 days + next 21 days.
/// Demo logins (all "Password123!"): admin@slotsync.dev, host@slotsync.dev, member@slotsync.dev.
/// </summary>
public static class DataSeeder
{
    public const string DemoPassword = "Password123!";

    private static readonly (string City, string[] Buildings, string[] Areas)[] Cities =
    [
        ("Bengaluru", ["Koramangala Hub", "Whitefield Tech Park"], ["80 Feet Rd, Koramangala", "ITPL Main Rd, Whitefield"]),
        ("Mumbai", ["BKC Business Centre", "Lower Parel Works"], ["G Block, Bandra Kurla Complex", "Senapati Bapat Marg, Lower Parel"]),
        ("Delhi NCR", ["Cyber City Tower", "Connaught Place Suites"], ["DLF Cyber City, Gurugram", "Barakhamba Rd, Connaught Place"]),
        ("Hyderabad", ["HITEC City Commons", "Banjara Hills Studio"], ["Madhapur, HITEC City", "Road No. 12, Banjara Hills"]),
        ("Pune", ["Baner Co-Work", "Kalyani Nagar Loft"], ["Baner Rd, Baner", "Airport Rd, Kalyani Nagar"]),
        ("Chennai", ["OMR Innovation Hub", "T. Nagar Business Bay"], ["Rajiv Gandhi Salai, Perungudi", "Usman Rd, T. Nagar"]),
    ];

    private static readonly (string Category, string Name, int Capacity, long RatePerHour, int Buffer, int MaxMinutes, string Amenities)[] Templates =
    [
        ("Meeting Room", "Boardroom", 10, 1500, 15, 480, "Projector,Whiteboard,Video conferencing"),
        ("Meeting Room", "Huddle Room", 6, 800, 10, 240, "TV screen,Whiteboard"),
        ("Conference Room", "Conference Hall", 20, 3500, 30, 600, "Projector,Video conferencing,Sound system"),
        ("Hot Desk", "Focus Desk", 1, 150, 0, 600, "Monitor,Wi-Fi,Locker"),
        ("Private Cabin", "Private Cabin", 4, 900, 15, 600, "Whiteboard,AC,Wi-Fi"),
        ("Phone Booth", "Phone Booth", 1, 200, 5, 120, "Soundproof,Wi-Fi"),
        ("Event Space", "Event Space", 60, 8000, 60, 720, "Stage,Sound system,Catering area"),
    ];

    private static readonly string[] FirstNames = ["Aarav", "Vivaan", "Aditya", "Vihaan", "Arjun", "Sai", "Reyansh", "Krishna", "Ishaan", "Rohan",
        "Ananya", "Diya", "Saanvi", "Aadhya", "Pari", "Myra", "Anika", "Riya", "Kavya", "Meera", "Zara", "Neha", "Priya", "Farhan", "Kabir"];
    private static readonly string[] LastNames = ["Sharma", "Verma", "Iyer", "Reddy", "Nair", "Patel", "Gupta", "Mehta", "Khan", "Das",
        "Joshi", "Kulkarni", "Menon", "Rao", "Singh", "Bose", "Chopra", "Pillai"];
    private static readonly string[] Purposes = ["Sprint planning", "Client pitch", "Interview loop", "Team stand-up", "Design review",
        "1:1", "Quarterly review", "Workshop", "Investor meeting", "Focus time", "Training session", "Product demo"];

    public static async Task SeedAsync(AppDbContext db, IPasswordHasher hasher, DateTime nowUtc, ILogger logger, CancellationToken ct = default)
    {
        if (await db.Users.AnyAsync(ct)) return;
        logger.LogInformation("Seeding demo data...");
        var rnd = new Random(42);
        var hash = hasher.Hash(DemoPassword); // hashing is deliberately slow, so hash once and reuse for demo users

        // Users
        User NewUser(string name, string email, UserRole role) => new()
            { FullName = name, Email = email, PasswordHash = hash, Role = role, CreatedAtUtc = nowUtc.AddDays(-200) };
        var admin = NewUser("Asha Admin", "admin@slotsync.dev", UserRole.Admin);
        var hosts = new List<User> { NewUser("Harsh Host", "host@slotsync.dev", UserRole.Host) };
        for (var i = 2; i <= Cities.Length; i++) hosts.Add(NewUser($"{FirstNames[i]} {LastNames[i]}", $"host{i}@slotsync.dev", UserRole.Host));
        var members = new List<User> { NewUser("Maya Member", "member@slotsync.dev", UserRole.Member) };
        while (members.Count < 100 - 1 - hosts.Count)
        {
            var name = $"{FirstNames[rnd.Next(FirstNames.Length)]} {LastNames[rnd.Next(LastNames.Length)]}";
            members.Add(NewUser(name, $"{name.Replace(' ', '.').ToLowerInvariant()}{members.Count}@example.com", UserRole.Member));
        }
        db.Users.AddRange([admin, .. hosts, .. members]);

        // Catalogue
        var categories = Templates.Select(t => t.Category).Distinct().ToDictionary(c => c, c => new ResourceCategory { Name = c });
        db.ResourceCategories.AddRange(categories.Values);

        var resources = new List<Resource>();
        var t = 0;
        for (var c = 0; c < Cities.Length; c++)
        {
            var (cityName, buildings, areas) = Cities[c];
            var city = new City { Name = cityName, Country = "India", TimeZoneId = "Asia/Kolkata" };
            db.Cities.Add(city);
            for (var b = 0; b < buildings.Length; b++)
            {
                var location = new Location
                {
                    Name = buildings[b], Address = $"{areas[b]}, {cityName}", City = city, Host = hosts[c],
                    Description = $"Flexible workspace in {areas[b].Split(", ").Last()} with high-speed Wi-Fi, reception and café.",
                };
                db.Locations.Add(location);
                for (var k = 0; k < 3; k++, t++)
                {
                    var tpl = Templates[t % Templates.Length];
                    var r = new Resource
                    {
                        Name = $"{tpl.Name} {(char)('A' + k)}",
                        Description = $"{tpl.Name} for up to {tpl.Capacity} {(tpl.Capacity == 1 ? "person" : "people")} at {buildings[b]}.",
                        Location = location,
                        Category = categories[tpl.Category],
                        Capacity = tpl.Capacity,
                        HourlyRateMinor = (tpl.RatePerHour + rnd.Next(0, 5) * 100) * 100, // rupees -> paise
                        Amenities = tpl.Amenities,
                        Policy = new BookingPolicy { BufferMinutes = tpl.Buffer, MaxDurationMinutes = tpl.MaxMinutes, MaxAdvanceDays = 90 },
                        AvailabilityRules = Hours(tpl.Category),
                    };
                    resources.Add(r);
                    db.Resources.Add(r);
                }
            }
        }
        await db.SaveChangesAsync(ct);

        // Bookings: walk each resource's opening hours day by day and drop in non-overlapping bookings.
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone));
        int[] durations = [30, 60, 60, 60, 90, 120, 120, 180, 240];
        var batch = new List<Booking>();
        var total = 0;

        foreach (var r in resources)
        {
            for (var day = today.AddDays(-180); day <= today.AddDays(21); day = day.AddDays(1))
            {
                foreach (var rule in r.AvailabilityRules.Where(a => a.DayOfWeek == day.DayOfWeek))
                {
                    var cursor = day.ToDateTime(rule.OpenTime);
                    var close = day.ToDateTime(rule.CloseTime);
                    while (true)
                    {
                        var start = cursor.AddMinutes(rnd.Next(0, 5) * 30);
                        var minutes = Math.Clamp(durations[rnd.Next(durations.Length)], r.Policy.MinDurationMinutes, r.Policy.MaxDurationMinutes);
                        var end = start.AddMinutes(minutes);
                        if (end > close) break;
                        cursor = end.AddMinutes(Math.Ceiling(r.Policy.BufferMinutes / 15.0) * 15);

                        var startUtc = TimeZoneInfo.ConvertTimeToUtc(start, zone);
                        var endUtc = TimeZoneInfo.ConvertTimeToUtc(end, zone);
                        var past = endUtc <= nowUtc;
                        var cancelled = rnd.NextDouble() < (past ? 0.12 : 0.10);
                        var user = members[rnd.Next(members.Count)];
                        var amount = BookingRules.CalculatePrice(r.HourlyRateMinor, minutes);
                        var created = startUtc.AddDays(-rnd.Next(1, 20));
                        if (created > nowUtc) created = nowUtc.AddMinutes(-rnd.Next(5, 600));

                        var booking = new Booking
                        {
                            ResourceId = r.Id, UserId = user.Id, StartUtc = startUtc, EndUtc = endUtc, DurationMinutes = minutes,
                            Attendees = rnd.Next(1, r.Capacity + 1), Purpose = Purposes[rnd.Next(Purposes.Length)],
                            Status = cancelled ? BookingStatus.Cancelled : past ? BookingStatus.Completed : BookingStatus.Confirmed,
                            AmountMinor = amount, Currency = "INR", CreatedAtUtc = created, UpdatedAtUtc = created,
                        };
                        booking.Payments.Add(new Payment
                        {
                            AmountMinor = amount, Currency = "INR", Provider = "simulated", ProviderReference = $"sim_ch_seed_{booking.Id:N}",
                            IdempotencyKey = $"seed-{booking.Id:N}", CreatedAtUtc = created, UpdatedAtUtc = created,
                            Status = cancelled ? PaymentStatus.Refunded : PaymentStatus.Succeeded,
                            RefundedAmountMinor = cancelled ? amount : 0,
                        });
                        batch.Add(booking);
                    }
                }
            }
            if (batch.Count >= 4000) total += await Flush(db, batch, ct);
        }
        total += await Flush(db, batch, ct);
        db.ChangeTracker.AutoDetectChangesEnabled = true;
        logger.LogInformation("Seeded {Users} users, {Resources} spaces, {Bookings} bookings", 100, resources.Count, total);
    }

    // One login per built-in staff role, e.g. warehouse@slotsync.dev. Idempotent: adds only missing ones.
    // Runs after RbacSeeder.SyncAsync so the roles exist.
    public static async Task EnsureRoleUsersAsync(AppDbContext db, IPasswordHasher hasher, DateTime nowUtc, CancellationToken ct = default)
    {
        (string Email, string Name, string Role)[] wanted =
        [
            ("orgadmin@slotsync.dev", "Omar OrgAdmin", SystemRoles.OrgAdmin),
            ("warehouse@slotsync.dev", "Wasim Warehouse", SystemRoles.WarehouseManager),
            ("inventory@slotsync.dev", "Isha Inventory", SystemRoles.InventoryManager),
            ("purchase@slotsync.dev", "Pooja Purchase", SystemRoles.PurchaseManager),
            ("sales@slotsync.dev", "Sahil Sales", SystemRoles.SalesManager),
            ("finance@slotsync.dev", "Farah Finance", SystemRoles.FinanceManager),
            ("staff@slotsync.dev", "Suresh Staff", SystemRoles.Staff),
            ("transport@slotsync.dev", "Tarun Transport", SystemRoles.TransportManager),
            ("driver@slotsync.dev", "Dev Driver", SystemRoles.Driver),
        ];
        var emails = wanted.Select(w => w.Email).ToList();
        var existing = await db.Users.Include(u => u.Roles).Where(u => emails.Contains(u.Email)).ToDictionaryAsync(u => u.Email, ct);
        var roles = await db.Roles.ToDictionaryAsync(r => r.Name, r => r.Id, ct);
        var hash = hasher.Hash(DemoPassword);
        foreach (var (email, name, role) in wanted)
        {
            if (!existing.TryGetValue(email, out var user))
            {
                db.Users.Add(new User
                {
                    FullName = name, Email = email, PasswordHash = hash, CreatedAtUtc = nowUtc,
                    Roles = [new UserRoleAssignment { RoleId = roles[role] }],
                });
            }
            else if (user.Roles.Count != 1 || user.Roles[0].RoleId != roles[role])
            {
                // Demo account drifted (e.g. after a migration rollback): put it back to exactly its intended role.
                db.UserRoles.RemoveRange(user.Roles.Where(r => r.RoleId != roles[role]));
                if (user.Roles.All(r => r.RoleId != roles[role]))
                    db.UserRoles.Add(new UserRoleAssignment { UserId = user.Id, RoleId = roles[role] });
            }
        }
        await db.SaveChangesAsync(ct);
    }

    private static async Task<int> Flush(AppDbContext db, List<Booking> batch, CancellationToken ct)
    {
        if (batch.Count == 0) return 0;
        db.Bookings.AddRange(batch);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear(); // keep memory flat: tracked entities from earlier batches are not needed
        var n = batch.Count;
        batch.Clear();
        return n;
    }

    private static List<AvailabilityRule> Hours(string category)
    {
        var (open, close, saturday) = category switch
        {
            "Hot Desk" => (new TimeOnly(7, 0), new TimeOnly(22, 0), true),
            "Event Space" => (new TimeOnly(9, 0), new TimeOnly(22, 0), true),
            _ => (new TimeOnly(8, 0), new TimeOnly(20, 0), true),
        };
        var days = Enum.GetValues<DayOfWeek>().Where(d => d is not (DayOfWeek.Saturday or DayOfWeek.Sunday)).ToList();
        var rules = days.Select(d => new AvailabilityRule { DayOfWeek = d, OpenTime = open, CloseTime = close }).ToList();
        if (saturday) rules.Add(new AvailabilityRule { DayOfWeek = DayOfWeek.Saturday, OpenTime = new TimeOnly(9, 0), CloseTime = new TimeOnly(17, 0) });
        return rules;
    }
}
