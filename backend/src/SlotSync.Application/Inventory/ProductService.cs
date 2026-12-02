using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Exceptions;
using SlotSync.Domain.Inventory;

namespace SlotSync.Application.Inventory;

public record ProductCategoryDto(int Id, string Name, string? Description, int ProductCount);
public record SaveProductCategoryRequest([Required, StringLength(80, MinimumLength = 2)] string Name, [StringLength(300)] string? Description);

public record ProductQuery(string? Search = null, int? CategoryId = null, bool? IsActive = true, string? Sort = null, int Page = 1, int PageSize = 20);

public record ProductDto(int Id, string Sku, string? Barcode, string Name, string? Description, int CategoryId, string CategoryName,
    UnitOfMeasure Unit, decimal PurchasePrice, decimal SellingPrice, decimal TaxRatePercent, decimal ReorderLevel,
    bool TracksExpiry, string? ImageUrl, bool IsActive, DateTime UpdatedAtUtc, Guid Version);

public record SaveProductRequest(
    [Required, RegularExpression("^[A-Z0-9][A-Z0-9-]{2,39}$", ErrorMessage = "SKU: 3-40 uppercase letters, digits or dashes.")] string Sku,
    [RegularExpression("^[0-9]{8,14}$", ErrorMessage = "Barcode: 8-14 digits.")] string? Barcode,
    [Required, StringLength(160, MinimumLength = 2)] string Name,
    [StringLength(2000)] string? Description,
    [Range(1, int.MaxValue)] int CategoryId,
    UnitOfMeasure Unit,
    [Range(typeof(decimal), "0", "100000000")] decimal PurchasePrice,
    [Range(typeof(decimal), "0", "100000000")] decimal SellingPrice,
    [Range(typeof(decimal), "0", "100")] decimal TaxRatePercent,
    [Range(typeof(decimal), "0", "100000000")] decimal ReorderLevel,
    bool TracksExpiry,
    [StringLength(500), Url] string? ImageUrl,
    bool IsActive = true,
    Guid? Version = null); // send back the version you loaded; required for updates

public class ProductService(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    // ---------- Categories ----------
    public Task<List<ProductCategoryDto>> CategoriesAsync(CancellationToken ct) =>
        db.ProductCategories.AsNoTracking().OrderBy(c => c.Name)
            .Select(c => new ProductCategoryDto(c.Id, c.Name, c.Description, db.Products.Count(p => p.CategoryId == c.Id && p.IsActive)))
            .ToListAsync(ct);

    public async Task<ProductCategoryDto> SaveCategoryAsync(int? id, SaveProductCategoryRequest r, CancellationToken ct)
    {
        var name = r.Name.Trim();
        if (await db.ProductCategories.AnyAsync(c => c.Name == name && c.Id != id, ct)) throw new ConflictException("A category with this name already exists.");
        var c = id is null ? db.ProductCategories.Add(new ProductCategory()).Entity
            : await db.ProductCategories.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(nameof(ProductCategory), id);
        c.Name = name;
        c.Description = r.Description?.Trim();
        await db.SaveChangesAsync(ct);
        return (await CategoriesAsync(ct)).First(x => x.Id == c.Id);
    }

    // ---------- Products ----------
    public Task<PagedResult<ProductDto>> SearchAsync(ProductQuery q, CancellationToken ct)
    {
        var query = db.Products.AsNoTracking();
        if (q.IsActive is not null) query = query.Where(p => p.IsActive == q.IsActive);
        if (q.CategoryId is not null) query = query.Where(p => p.CategoryId == q.CategoryId);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var s = q.Search.Trim();
            // Exact barcode/SKU scans hit unique indexes; name search is a LIKE.
            query = query.Where(p => p.Sku == s.ToUpper() || p.Barcode == s || p.Name.Contains(s) || p.Sku.Contains(s));
        }
        query = q.Sort switch
        {
            "name" => query.OrderBy(p => p.Name).ThenBy(p => p.Id),
            "price" => query.OrderBy(p => p.SellingPrice).ThenBy(p => p.Id),
            "price_desc" => query.OrderByDescending(p => p.SellingPrice).ThenBy(p => p.Id),
            "updated" => query.OrderByDescending(p => p.UpdatedAtUtc).ThenBy(p => p.Id),
            _ => query.OrderBy(p => p.Sku),
        };
        return query.Select(Projection).ToPagedAsync(q.Page, q.PageSize, ct);
    }

    public async Task<ProductDto> GetAsync(int id, CancellationToken ct) =>
        await db.Products.AsNoTracking().Where(p => p.Id == id).Select(Projection).FirstOrDefaultAsync(ct)
        ?? throw new NotFoundException(nameof(Product), id);

    public async Task<ProductDto> CreateAsync(SaveProductRequest r, CancellationToken ct)
    {
        await ValidateAsync(r, null, ct);
        var now = clock.UtcNow();
        var p = new Product { CreatedAtUtc = now };
        Apply(p, r, now);
        db.Products.Add(p);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            if (await LostUniqueRace(r, null, ct)) throw new ConflictException("SKU or barcode is already used by another product.");
            throw;
        }
        db.Audit(currentUser.UserId, "product.created", nameof(Product), p.Id, now, p.Sku);
        await db.SaveChangesAsync(ct);
        return await GetAsync(p.Id, ct);
    }

    public async Task<ProductDto> UpdateAsync(int id, SaveProductRequest r, CancellationToken ct)
    {
        var p = await db.Products.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(nameof(Product), id);
        if (r.Version is null) throw new DomainException("Version is required when updating a product.");
        if (r.Version != p.Version) throw new ConflictException("Someone else changed this product. Reload it and try again.");
        await ValidateAsync(r, id, ct);

        var now = clock.UtcNow();
        Apply(p, r, now);
        p.Version = Guid.NewGuid(); // EF adds "WHERE Version = @original": a concurrent save in between affects 0 rows
        db.Audit(currentUser.UserId, "product.updated", nameof(Product), id, now, r.IsActive ? null : "deactivated");
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("Someone else changed this product. Reload it and try again."); }
        catch (DbUpdateException)
        {
            if (await LostUniqueRace(r, id, ct)) throw new ConflictException("SKU or barcode is already used by another product.");
            throw;
        }
        return await GetAsync(id, ct);
    }

    // Soft delete: stock history, orders and invoices keep referring to the product.
    public async Task DeactivateAsync(int id, CancellationToken ct)
    {
        var p = await db.Products.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(nameof(Product), id);
        p.IsActive = false;
        p.Version = Guid.NewGuid();
        p.UpdatedAtUtc = clock.UtcNow();
        db.Audit(currentUser.UserId, "product.deactivated", nameof(Product), id, p.UpdatedAtUtc, p.Sku);
        await db.SaveChangesAsync(ct);
    }

    // Another request inserted the same SKU/barcode between our check and our save (unique index fired).
    // Re-check instead of assuming: any OTHER database error must surface as a 500, not be mislabelled as a duplicate.
    private async Task<bool> LostUniqueRace(SaveProductRequest r, int? id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        return await db.Products.AnyAsync(p => p.Id != id && (p.Sku == r.Sku || (r.Barcode != null && p.Barcode == r.Barcode)), ct);
    }

    private async Task ValidateAsync(SaveProductRequest r, int? id, CancellationToken ct)
    {
        if (!await db.ProductCategories.AnyAsync(c => c.Id == r.CategoryId, ct)) throw new DomainException("Unknown category.");
        if (r.Barcode is { Length: 13 } b && !Barcodes.IsValidEan13(b)) throw new DomainException("Barcode check digit is wrong (EAN-13).");
        if (await db.Products.AnyAsync(p => p.Sku == r.Sku && p.Id != id, ct)) throw new ConflictException($"SKU {r.Sku} is already used.");
        if (!string.IsNullOrEmpty(r.Barcode) && await db.Products.AnyAsync(p => p.Barcode == r.Barcode && p.Id != id, ct))
            throw new ConflictException($"Barcode {r.Barcode} is already used.");
    }

    private static void Apply(Product p, SaveProductRequest r, DateTime now)
    {
        p.Sku = r.Sku;
        p.Barcode = string.IsNullOrWhiteSpace(r.Barcode) ? null : r.Barcode;
        p.Name = r.Name.Trim();
        p.Description = r.Description?.Trim();
        p.CategoryId = r.CategoryId;
        p.Unit = r.Unit;
        p.PurchasePrice = decimal.Round(r.PurchasePrice, 2);
        p.SellingPrice = decimal.Round(r.SellingPrice, 2);
        p.TaxRatePercent = decimal.Round(r.TaxRatePercent, 2);
        p.ReorderLevel = decimal.Round(r.ReorderLevel, 3);
        p.TracksExpiry = r.TracksExpiry;
        p.ImageUrl = string.IsNullOrWhiteSpace(r.ImageUrl) ? null : r.ImageUrl;
        p.IsActive = r.IsActive;
        p.UpdatedAtUtc = now;
    }

    private static readonly System.Linq.Expressions.Expression<Func<Product, ProductDto>> Projection = p => new ProductDto(
        p.Id, p.Sku, p.Barcode, p.Name, p.Description, p.CategoryId, p.Category.Name, p.Unit, p.PurchasePrice, p.SellingPrice,
        p.TaxRatePercent, p.ReorderLevel, p.TracksExpiry, p.ImageUrl, p.IsActive, p.UpdatedAtUtc, p.Version);
}
