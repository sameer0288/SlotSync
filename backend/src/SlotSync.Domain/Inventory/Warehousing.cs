using SlotSync.Domain.Entities;

namespace SlotSync.Domain.Inventory;

public enum LocationType { Storage = 0, Receiving = 1, Dispatch = 2, Quarantine = 3 }

public enum UnitOfMeasure { Piece = 0, Kilogram = 1, Gram = 2, Litre = 3, Millilitre = 4, Box = 5, Pack = 6, Dozen = 7, Metre = 8 }

public class Warehouse
{
    public int Id { get; set; }
    public string Code { get; set; } = "";   // "BLR-01": short, unique, printed on documents
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public int CityId { get; set; }          // reuses the workspace City list (one place for cities/time zones)
    public City City { get; set; } = null!;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public List<WarehouseLocation> Locations { get; set; } = [];
}

// A bin / shelf / dock inside a warehouse. Capacity is in abstract "units" (pallet slots); the warehouse's
// capacity is the sum of its storage locations (derived, not stored twice).
public class WarehouseLocation
{
    public int Id { get; set; }
    public int WarehouseId { get; set; }
    public string Code { get; set; } = "";   // "A-01-03" = zone A, aisle 01, level 03
    public string Zone { get; set; } = "";   // "A"
    public LocationType Type { get; set; } = LocationType.Storage;
    public int CapacityUnits { get; set; }
    public bool IsActive { get; set; } = true;
}

public class ProductCategory
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
}

public class Product
{
    public int Id { get; set; }
    public string Sku { get; set; } = "";
    public string? Barcode { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int CategoryId { get; set; }
    public ProductCategory Category { get; set; } = null!;
    public UnitOfMeasure Unit { get; set; } = UnitOfMeasure.Piece;
    public decimal PurchasePrice { get; set; }   // decimal(18,2): money is never float
    public decimal SellingPrice { get; set; }
    public decimal TaxRatePercent { get; set; }  // GST slab: 0, 5, 12, 18, 28
    public decimal ReorderLevel { get; set; }    // decimal(18,3): kg/litres can be fractional
    public bool TracksExpiry { get; set; }
    public string? ImageUrl { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    // Optimistic concurrency: two people editing the same product -> the second save gets 409, not a silent overwrite.
    public Guid Version { get; set; } = Guid.NewGuid();
}

// Warehouse scope for users without warehouse.all (Warehouse Manager, Inventory Manager, Staff).
public class UserWarehouse
{
    public Guid UserId { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;
}

public static class Barcodes
{
    // EAN-13 check digit: weights 1,3,1,3... over the first 12 digits.
    public static int Ean13CheckDigit(string first12)
    {
        var sum = 0;
        for (var i = 0; i < 12; i++) sum += (first12[i] - '0') * (i % 2 == 0 ? 1 : 3);
        return (10 - sum % 10) % 10;
    }

    public static bool IsValidEan13(string code) =>
        code.Length == 13 && code.All(char.IsAsciiDigit) && Ean13CheckDigit(code[..12]) == code[12] - '0';
}
