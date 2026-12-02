using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SlotSync.Application.Bookings;
using SlotSync.Application.Common;
using SlotSync.Application.Inventory;
using SlotSync.Application.Payments;
using SlotSync.Domain.Access;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Inventory;

namespace SlotSync.DatabaseTests;

[Collection(SqlServerCollection.Name)]
public class SqlServerTests(SqlServerFixture sql)
{
    [Fact] // Every migration applies on a real SQL Server and the model has nothing un-migrated.
    public async Task Migrations_apply_and_match_the_model()
    {
        await using var db = sql.NewContext();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges(), "Model changed without a migration: run dotnet ef migrations add.");
    }

    [Fact] // 30 parallel transactions asking for the next PO number: real row locks must hand out 1..30 exactly once.
    public async Task Concurrent_document_numbers_are_unique_and_gap_free()
    {
        var prefix = $"T{Random.Shared.Next(1000, 9999)}";
        var numbers = await Task.WhenAll(Enumerable.Range(0, 30).Select(async _ =>
        {
            await using var db = sql.NewContext();
            return await db.ExecuteInTransactionAsync(ct => DocumentNumbers.NextAsync(db, prefix, 2026, ct), default);
        }));

        Assert.Equal(30, numbers.Distinct().Count());
        Assert.Equal(Enumerable.Range(1, 30).Select(i => DocumentNumbers.Format(prefix, 2026, i)).Order(), numbers.Order());
    }

    [Fact] // The database itself rejects bad data even if application validation were bypassed.
    public async Task Product_constraints_are_enforced_by_sql_server()
    {
        await using var db = sql.NewContext();
        var cat = new ProductCategory { Name = $"C{Guid.NewGuid():N}"[..20] };
        Product P(string sku, string? barcode, decimal price = 10) =>
            new() { Sku = sku, Barcode = barcode, Name = "x", Category = cat, PurchasePrice = price, SellingPrice = price };

        // Two products without a barcode are fine: the filtered unique index ignores NULLs.
        var a = $"A{Guid.NewGuid():N}"[..12].ToUpperInvariant();
        db.Products.AddRange(P(a, null), P(a + "B", null));
        await db.SaveChangesAsync();

        db.Products.Add(P(a, null)); // duplicate SKU
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        db.Products.Add(new Product { Sku = a + "C", Name = "x", CategoryId = cat.Id, PurchasePrice = -1 }); // CHECK price >= 0
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact] // Optimistic concurrency on a real database: the second editor of the same version gets 409.
    public async Task Concurrent_product_edits_second_writer_gets_conflict()
    {
        int id; Guid version; int catId;
        await using (var setup = sql.NewContext())
        {
            var cat = new ProductCategory { Name = $"C{Guid.NewGuid():N}"[..20] };
            var p = new Product { Sku = $"E{Guid.NewGuid():N}"[..12].ToUpperInvariant(), Name = "Edit me", Category = cat, SellingPrice = 10 };
            setup.Products.Add(p);
            await setup.SaveChangesAsync();
            (id, version, catId) = (p.Id, p.Version, cat.Id);
        }

        SaveProductRequest Edit(string name, string sku) => new(sku, null, name, null, catId, UnitOfMeasure.Piece, 5, 10, 18, 0, false, null, true, version);
        var user = new TestUser(Guid.NewGuid(), Permissions.ProductsManage);
        await using var db1 = sql.NewContext();
        await using var db2 = sql.NewContext();
        var sku = (await db1.Products.AsNoTracking().FirstAsync(p => p.Id == id)).Sku;

        await new ProductService(db1, user, TimeProvider.System).UpdateAsync(id, Edit("First", sku), default);
        await Assert.ThrowsAsync<ConflictException>(() => new ProductService(db2, user, TimeProvider.System).UpdateAsync(id, Edit("Second", sku), default));
    }

    [Fact] // The headline guarantee, now on real SQL Server: 10 simultaneous bookings for one slot -> exactly 1 wins.
    public async Task Double_booking_is_prevented_under_real_concurrency()
    {
        var ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
        int resourceId;
        List<Guid> users;
        await using (var setup = sql.NewContext())
        {
            var host = new User { FullName = "H", Email = $"h{Guid.NewGuid():N}@t.dev" };
            var resource = new Resource
            {
                Name = "Race Room", Capacity = 4, HourlyRateMinor = 100_000,
                Category = new ResourceCategory { Name = $"RC{Guid.NewGuid():N}"[..20] },
                Location = new Location { Name = "L", Address = "A", Host = host, City = new City { Name = $"City{Guid.NewGuid():N}"[..20], Country = "India" } },
                AvailabilityRules = Enum.GetValues<DayOfWeek>().Select(d => new AvailabilityRule { DayOfWeek = d, OpenTime = new(6, 0), CloseTime = new(22, 0) }).ToList(),
            };
            var members = Enumerable.Range(0, 10).Select(i => new User { FullName = $"M{i}", Email = $"m{i}-{Guid.NewGuid():N}@t.dev" }).ToList();
            setup.AddRange(host, resource);
            setup.Users.AddRange(members);
            await setup.SaveChangesAsync();
            (resourceId, users) = (resource.Id, members.Select(m => m.Id).ToList());
        }

        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, ist)).AddDays(2);
        var start = TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(10, 0)), ist);
        var request = new CreateBookingRequest(resourceId, start, start.AddHours(1), 2, "race");

        var results = await Task.WhenAll(users.Select(async userId =>
        {
            await using var db = sql.NewContext();
            var me = new TestUser(userId, Permissions.WorkspaceBook);
            var payments = new PaymentService(db, me, TimeProvider.System, new ApprovingGateway(), NullLogger<PaymentService>.Instance);
            try { await new BookingService(db, me, TimeProvider.System, payments).CreateAsync(request, default); return "ok"; }
            catch (ConflictException) { return "conflict"; }
        }));

        Assert.Equal(1, results.Count(r => r == "ok"));
        Assert.Equal(9, results.Count(r => r == "conflict"));
        await using var check = sql.NewContext();
        Assert.Equal(1, await check.Bookings.CountAsync(b => b.ResourceId == resourceId));
    }
}
