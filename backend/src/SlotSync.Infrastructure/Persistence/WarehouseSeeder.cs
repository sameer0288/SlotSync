using Microsoft.EntityFrameworkCore;
using SlotSync.Domain.Inventory;

namespace SlotSync.Infrastructure.Persistence;

/// <summary>
/// Development demo data for the warehouse module (deterministic, Random seed 7). Idempotent: skips what exists.
/// 3 distribution centres with zoned bins, 15 categories, ~200 products with valid EAN-13 barcodes,
/// and warehouse scopes for the demo warehouse/inventory/staff users.
/// </summary>
public static class WarehouseSeeder
{
    private static readonly (string Code, string Name, string City, string Address)[] Centres =
    [
        ("BLR-01", "Bengaluru Central DC", "Bengaluru", "Plot 14, KIADB Industrial Area, Hoskote, Bengaluru"),
        ("BOM-01", "Mumbai Bhiwandi DC", "Mumbai", "Gala 7, Rajlaxmi Logistics Park, Bhiwandi, Thane"),
        ("DEL-01", "Delhi NCR Gurugram DC", "Delhi NCR", "Khasra 221, Sector 37, Pace City II, Gurugram"),
    ];

    // Category -> (unit, GST %, tracks expiry, price range in rupees, products "name|pack" ...)
    private static readonly (string Name, UnitOfMeasure Unit, decimal Tax, bool Expiry, int Min, int Max, string[] Items)[] Catalog =
    [
        ("Fresh Produce", UnitOfMeasure.Kilogram, 0, true, 20, 160, ["Potatoes", "Fresh Tomatoes", "Onions", "Garlic", "Ginger", "Green Chillies", "Carrots", "Cauliflower", "Spinach", "Lemons", "Cucumbers", "Capsicum"]),
        ("Dairy & Eggs", UnitOfMeasure.Piece, 5, true, 25, 600, ["Egg Tray 30", "Toned Milk 1L", "Paneer 200g", "Curd 400g", "Butter 500g", "Cheese Slices 200g", "Ghee 1L", "Fresh Cream 250ml", "Buttermilk 500ml", "Brown Eggs 12"]),
        ("Grains & Pulses", UnitOfMeasure.Kilogram, 5, true, 45, 240, ["Basmati Rice", "Sona Masoori Rice", "Toor Dal", "Moong Dal", "Chana Dal", "Masoor Dal", "Wheat Atta", "Besan", "Rajma", "Poha", "Rava"]),
        ("Spices", UnitOfMeasure.Gram, 5, true, 30, 450, ["Black Pepper 100g", "Turmeric Powder 200g", "Red Chilli Powder 200g", "Coriander Powder 200g", "Cumin Seeds 100g", "Garam Masala 100g", "Cardamom 50g", "Cloves 50g", "Mustard Seeds 100g", "Hing 50g"]),
        ("Edible Oils", UnitOfMeasure.Litre, 5, true, 120, 2200, ["Cooking Oil 1L", "Sunflower Oil 5L", "Mustard Oil 1L", "Groundnut Oil 1L", "Rice Bran Oil 5L", "Olive Oil 1L", "Coconut Oil 500ml", "Sesame Oil 1L"]),
        ("Beverages", UnitOfMeasure.Piece, 12, true, 20, 650, ["Assam Tea 500g", "Filter Coffee 500g", "Green Tea 25 bags", "Mango Drink 1.2L", "Mineral Water 1L", "Soda 750ml", "Instant Coffee 100g", "Orange Juice 1L"]),
        ("Snacks", UnitOfMeasure.Pack, 12, true, 10, 250, ["Potato Chips 50g", "Namkeen Mix 400g", "Salted Peanuts 200g", "Cream Biscuits 150g", "Digestive Biscuits 250g", "Rusk 300g", "Banana Chips 200g", "Roasted Makhana 100g"]),
        ("Frozen Foods", UnitOfMeasure.Pack, 12, true, 80, 450, ["Frozen Peas 500g", "Frozen Corn 500g", "Veg Nuggets 400g", "Paratha 5 pcs", "Ice Cream 1L", "French Fries 750g"]),
        ("Personal Care", UnitOfMeasure.Piece, 18, false, 40, 600, ["Bath Soap 100g", "Shampoo 340ml", "Toothpaste 150g", "Hand Wash 200ml", "Face Wash 100ml", "Body Lotion 400ml", "Toothbrush Soft", "Hair Oil 300ml", "Deodorant 150ml"]),
        ("Household Cleaning", UnitOfMeasure.Piece, 18, false, 30, 700, ["Detergent Powder 1kg", "Dishwash Liquid 750ml", "Floor Cleaner 1L", "Toilet Cleaner 500ml", "Glass Cleaner 500ml", "Scrub Pads 3 pcs", "Garbage Bags 30 pcs", "Liquid Detergent 2L"]),
        ("Baby Care", UnitOfMeasure.Pack, 12, true, 150, 1400, ["Baby Diapers M 50", "Baby Wipes 72", "Baby Powder 200g", "Baby Lotion 200ml", "Infant Formula 400g", "Baby Shampoo 200ml"]),
        ("Stationery", UnitOfMeasure.Piece, 12, false, 5, 450, ["A4 Paper Ream", "Ball Pens Box 10", "Notebook 200 pages", "Stapler", "Sticky Notes", "Whiteboard Marker Set", "File Folder", "Calculator"]),
        ("Packaging Materials", UnitOfMeasure.Box, 18, false, 40, 1600, ["Carton Box Small 25", "Carton Box Large 25", "Bubble Wrap Roll", "Packing Tape 6 rolls", "Stretch Film Roll", "Shipping Labels 500", "Pallet Wrap", "Poly Mailers 100"]),
        ("Hardware", UnitOfMeasure.Piece, 18, false, 25, 2500, ["Padlock", "Screwdriver Set", "LED Bulb 9W", "Extension Board", "Measuring Tape 5m", "Safety Gloves", "Hammer", "Cable Ties 100"]),
        ("Electronics Accessories", UnitOfMeasure.Piece, 18, false, 150, 3500, ["USB-C Cable 1m", "Phone Charger 20W", "Power Bank 10000mAh", "Wireless Mouse", "Keyboard", "Earphones", "HDMI Cable 2m", "Barcode Scanner"]),
    ];

    public static async Task SeedAsync(AppDbContext db, DateTime nowUtc, CancellationToken ct = default)
    {
        var rnd = new Random(7);

        if (!await db.Warehouses.AnyAsync(ct))
        {
            var cities = await db.Cities.ToDictionaryAsync(c => c.Name, c => c.Id, ct);
            foreach (var (code, name, city, address) in Centres.Where(c => cities.ContainsKey(c.City)))
            {
                var w = new Warehouse { Code = code, Name = name, Address = address, CityId = cities[city], CreatedAtUtc = nowUtc.AddDays(-200) };
                // Zone A: fast movers near dispatch (small bins); B: medium; C: bulk/pallets.
                foreach (var (zone, aisles, levels, capacity) in new[] { ("A", 4, 4, 40), ("B", 4, 3, 60), ("C", 3, 3, 120) })
                    for (var a = 1; a <= aisles; a++)
                        for (var lv = 1; lv <= levels; lv++)
                            w.Locations.Add(new WarehouseLocation { Code = $"{zone}-{a:D2}-{lv:D2}", Zone = zone, CapacityUnits = capacity });
                w.Locations.Add(new WarehouseLocation { Code = "RCV-01", Zone = "DOCK", Type = LocationType.Receiving, CapacityUnits = 300 });
                w.Locations.Add(new WarehouseLocation { Code = "DSP-01", Zone = "DOCK", Type = LocationType.Dispatch, CapacityUnits = 300 });
                w.Locations.Add(new WarehouseLocation { Code = "QRN-01", Zone = "QRN", Type = LocationType.Quarantine, CapacityUnits = 100 });
                db.Warehouses.Add(w);
            }
            await db.SaveChangesAsync(ct);
        }

        if (!await db.Products.AnyAsync(ct))
        {
            var serial = 0;
            foreach (var (catName, unit, tax, expiry, min, max, items) in Catalog)
            {
                var category = await db.ProductCategories.FirstOrDefaultAsync(c => c.Name == catName, ct)
                               ?? db.ProductCategories.Add(new ProductCategory { Name = catName }).Entity;
                var prefix = new string(catName.Where(char.IsLetter).Take(3).ToArray()).ToUpperInvariant();
                var n = 0;
                // Base item plus a bulk variant for most items gives ~200 products.
                foreach (var item in items.SelectMany(i => rnd.NextDouble() < 0.75 ? new[] { i, $"{i} (Bulk)" } : [i]))
                {
                    var cost = Math.Round((decimal)(min + rnd.NextDouble() * (max - min)), 2);
                    if (item.EndsWith("(Bulk)")) cost *= 9.5m;
                    var first12 = $"890{1000000 + ++serial * 37:D7}{rnd.Next(10, 99)}";
                    db.Products.Add(new Product
                    {
                        Sku = $"{prefix}-{++n:D4}",
                        Barcode = first12 + Barcodes.Ean13CheckDigit(first12),
                        Name = item,
                        Description = $"{item} — {catName.ToLowerInvariant()}.",
                        Category = category,
                        Unit = item.EndsWith("(Bulk)") ? UnitOfMeasure.Box : unit,
                        PurchasePrice = decimal.Round(cost, 2),
                        SellingPrice = decimal.Round(cost * (1.12m + (decimal)rnd.NextDouble() * 0.25m), 2),
                        TaxRatePercent = tax,
                        ReorderLevel = rnd.Next(2, 12) * 10,
                        TracksExpiry = expiry,
                        IsActive = rnd.NextDouble() > 0.03, // a few discontinued items for filters
                        CreatedAtUtc = nowUtc.AddDays(-rnd.Next(30, 200)),
                        UpdatedAtUtc = nowUtc.AddDays(-rnd.Next(0, 30)),
                    });
                }
            }
            await db.SaveChangesAsync(ct);
        }

        // Scope demo users: warehouse/staff -> Bengaluru only; inventory -> Bengaluru + Mumbai.
        var codes = await db.Warehouses.ToDictionaryAsync(w => w.Code, w => w.Id, ct);
        foreach (var (email, whs) in new[] { ("warehouse@slotsync.dev", new[] { "BLR-01" }), ("staff@slotsync.dev", ["BLR-01"]), ("inventory@slotsync.dev", ["BLR-01", "BOM-01"]) })
        {
            var userId = await db.Users.Where(u => u.Email == email).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
            if (userId is null || await db.UserWarehouses.AnyAsync(uw => uw.UserId == userId, ct)) continue;
            db.UserWarehouses.AddRange(whs.Where(codes.ContainsKey).Select(c => new UserWarehouse { UserId = userId.Value, WarehouseId = codes[c] }));
        }
        await db.SaveChangesAsync(ct);
    }
}
