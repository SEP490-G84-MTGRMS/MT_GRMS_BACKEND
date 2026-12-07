using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Repository truy vấn và khóa dữ liệu phục vụ bán hàng POS, quản lý hóa đơn và tồn kho FEFO.
/// </summary>
public class OrderRepository : GenericRepository<Order>, IOrderRepository
{
    public OrderRepository(AppDbContext context) : base(context)
    {
    }

    /// <summary>Lấy thông tin chi nhánh đang hoạt động theo ID.</summary>
    public async Task<Branch?> GetBranchByIdAsync(Guid branchId, CancellationToken cancellationToken = default)
    {
        return await _context.Branches.FirstOrDefaultAsync(b => b.Id == branchId && !b.IsDeleted, cancellationToken);
    }

    /// <summary>Lấy hồ sơ khách hàng theo ID (phục vụ tích điểm và ghi nợ).</summary>
    public async Task<Customer?> GetCustomerByIdAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        return await _context.Customers.FirstOrDefaultAsync(c => c.Id == customerId && !c.IsDeleted, cancellationToken);
    }

    /// <summary>Nạp danh sách sản phẩm kèm các ĐVT (ProductUnits) theo tập ProductId.</summary>
    public async Task<Dictionary<Guid, Product>> GetProductsByIdsAsync(IEnumerable<Guid> productIds, CancellationToken cancellationToken = default)
    {
        var idList = productIds.Distinct().ToList();
        return await _context.Products
            .Include(p => p.Units)
            .Where(p => idList.Contains(p.Id) && !p.IsDeleted)
            .ToDictionaryAsync(p => p.Id, cancellationToken);
    }

    /// <summary>Lấy danh sách lô tồn kho còn hạn của sản phẩm theo thứ tự FEFO (ưu tiên sắp hết hạn trước) và khóa dòng FOR UPDATE.</summary>
    public async Task<IReadOnlyList<BranchStock>> GetBranchStocksForProductFefoAsync(Guid branchId, Guid productId, CancellationToken cancellationToken = default)
    {
        var storeToday = BranchStockAvailability.StoreToday;
        var storeTodayDateOnly = DateOnly.FromDateTime(storeToday);
        if (_context.Database.IsNpgsql())
        {
            return await _context.BranchStocks
                .FromSqlInterpolated($@"
                    SELECT * FROM ""BranchStocks""
                    WHERE ""BranchId"" = {branchId}
                      AND ""ProductId"" = {productId}
                      AND ""QuantityOnHand"" > 0
                      AND (""ExpiryDate"" IS NULL OR ""ExpiryDate""::date >= {storeTodayDateOnly})
                      AND NOT ""IsDeleted""
                    ORDER BY ""ExpiryDate"" ASC NULLS LAST, ""CreatedAt"" ASC
                    FOR UPDATE")
                .ToListAsync(cancellationToken);
        }

        return await _context.BranchStocks
            .Where(s => s.BranchId == branchId && s.ProductId == productId && s.QuantityOnHand > 0 && !s.IsDeleted
                && (!s.ExpiryDate.HasValue || s.ExpiryDate.Value.Date >= storeToday))
            .OrderBy(s => s.ExpiryDate ?? DateTime.MaxValue)
            .ThenBy(s => s.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Lấy đúng 1 lô hàng theo BranchStockId (có khóa dòng FOR UPDATE khi thu ngân chọn đích danh lô).</summary>
    public async Task<BranchStock?> GetBranchStockByIdAsync(Guid branchId, Guid productId, Guid batchId, CancellationToken cancellationToken = default)
    {
        if (_context.Database.IsNpgsql())
        {
            return await _context.BranchStocks
                .FromSqlInterpolated($@"
                    SELECT * FROM ""BranchStocks""
                    WHERE ""Id"" = {batchId}
                      AND ""BranchId"" = {branchId}
                      AND ""ProductId"" = {productId}
                      AND NOT ""IsDeleted""
                    FOR UPDATE")
                .FirstOrDefaultAsync(cancellationToken);
        }

        return await _context.BranchStocks.FirstOrDefaultAsync(
            s => s.Id == batchId && s.BranchId == branchId && s.ProductId == productId && !s.IsDeleted,
            cancellationToken);
    }

    /// <summary>Lấy đầy đủ đơn hàng kèm Chi nhánh, Khách hàng và các dòng OrderDetails.</summary>
    public async Task<Order?> GetOrderWithDetailsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _dbSet
            .Include(o => o.Branch)
            .Include(o => o.Customer)
            .Include(o => o.Details)
                .ThenInclude(d => d.Product)
            .FirstOrDefaultAsync(o => o.Id == id && !o.IsDeleted, cancellationToken);
    }

    /// <summary>Khóa dòng đơn hàng trên PostgreSQL trước khi xác nhận thanh toán / hủy để tránh race condition.</summary>
    public async Task<Order?> GetOrderWithDetailsForUpdateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (_context.Database.IsNpgsql())
        {
            var locked = await _dbSet
                .FromSqlInterpolated($@"
                    SELECT * FROM ""Orders""
                    WHERE ""OrderID"" = {id}
                      AND NOT ""IsDeleted""
                    FOR UPDATE")
                .FirstOrDefaultAsync(cancellationToken);

            if (locked == null)
            {
                return null;
            }

            await _context.Entry(locked).Reference(o => o.Branch).LoadAsync(cancellationToken);
            await _context.Entry(locked).Reference(o => o.Customer).LoadAsync(cancellationToken);
            await _context.Entry(locked).Collection(o => o.Details).Query()
                .Include(d => d.Product)
                .LoadAsync(cancellationToken);

            return locked;
        }

        return await GetOrderWithDetailsAsync(id, cancellationToken);
    }

    /// <summary>Lấy danh sách sản phẩm bán tại POS trực tiếp từ Products + ProductUnits và tồn kho từ BranchStocks.</summary>
    public async Task<(IReadOnlyList<Product> Products, IReadOnlyList<BranchStock> Stocks, int TotalCount)> GetPosProductsPagedAsync(
        Guid branchId,
        string? searchTerm,
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = _context.Products
            .AsNoTracking()
            .Include(p => p.Category)
            .Include(p => p.Units.Where(u => !u.IsDeleted))
            .Where(p =>
                p.BranchId == branchId
                && p.Status == ProductStatus.Active
                && !p.IsRawMaterial
                && !p.IsDeleted);

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim().ToLower();
            query = query.Where(p =>
                p.Name.ToLower().Contains(term)
                || p.ProductCode.ToLower().Contains(term)
                || (p.Barcode != null && p.Barcode.ToLower().Contains(term))
                || p.Units.Any(u => !u.IsDeleted && u.Barcode != null && u.Barcode.ToLower().Contains(term)));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        if (totalCount == 0)
        {
            return (Array.Empty<Product>(), Array.Empty<BranchStock>(), 0);
        }

        var safePageIndex = pageIndex < 1 ? 1 : pageIndex;
        var safePageSize = pageSize < 1 ? 1 : (pageSize > 500 ? 500 : pageSize);

        var products = await query
            .OrderByDescending(p => p.IsFavorite)
            .ThenBy(p => p.Name)
            .ThenBy(p => p.ProductCode)
            .Skip((safePageIndex - 1) * safePageSize)
            .Take(safePageSize)
            .ToListAsync(cancellationToken);

        var productIds = products.Select(p => p.Id).ToList();
        var stocks = await _context.BranchStocks
            .AsNoTracking()
            .Where(bs => bs.BranchId == branchId && productIds.Contains(bs.ProductId) && !bs.IsDeleted)
            .ToListAsync(cancellationToken);

        return (products, stocks, totalCount);
    }

    /// <summary>Tra cứu nhanh 1 sản phẩm đang bán tại chi nhánh theo Barcode/SKU của Product hoặc Barcode của ProductUnit.</summary>
    public async Task<(Product? Product, IReadOnlyList<BranchStock> Stocks)> GetPosProductByBarcodeAsync(
        Guid branchId,
        string barcode,
        CancellationToken cancellationToken = default)
    {
        var normalized = barcode.Trim().ToLower();

        var product = await _context.Products
            .AsNoTracking()
            .Include(p => p.Category)
            .Include(p => p.Units.Where(u => !u.IsDeleted))
            .Where(p =>
                p.BranchId == branchId
                && p.Status == ProductStatus.Active
                && !p.IsRawMaterial
                && !p.IsDeleted)
            .FirstOrDefaultAsync(p =>
                (p.Barcode != null && p.Barcode.ToLower() == normalized)
                || p.ProductCode.ToLower() == normalized
                || p.Units.Any(u => !u.IsDeleted && u.Barcode != null && u.Barcode.ToLower() == normalized),
                cancellationToken);

        if (product == null)
        {
            return (null, Array.Empty<BranchStock>());
        }

        var stocks = await _context.BranchStocks
            .AsNoTracking()
            .Where(bs => bs.BranchId == branchId && bs.ProductId == product.Id && !bs.IsDeleted)
            .ToListAsync(cancellationToken);

        return (product, stocks);
    }

    /// <summary>Tìm sản phẩm mẫu cùng mã vạch/SKU trong gian hàng để tự gợi ý thông tin khi thêm nhanh hàng hóa tại quầy.</summary>
    public async Task<Product?> FindProductTemplateByBarcodeInTenantAsync(
        string barcode,
        CancellationToken cancellationToken = default)
    {
        var normalized = (barcode ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized))
        {
            return null;
        }

        return await _context.Products
            .AsNoTracking()
            .Include(p => p.Category)
            .Include(p => p.Units.Where(u => !u.IsDeleted))
            .Where(p => !p.IsRawMaterial && !p.IsDeleted)
            .FirstOrDefaultAsync(p =>
                (p.Barcode != null && p.Barcode.ToLower() == normalized)
                || p.ProductCode.ToLower() == normalized
                || p.Units.Any(u => !u.IsDeleted && u.Barcode != null && u.Barcode.ToLower() == normalized),
                cancellationToken);
    }

    /// <summary>Kiểm tra trùng mã hàng hoặc mã vạch trong phạm vi một chi nhánh.</summary>
    public async Task<(bool CodeExists, bool BarcodeExists)> ExistsProductCodeOrBarcodeInBranchAsync(
        Guid branchId,
        string productCode,
        string? barcode,
        CancellationToken cancellationToken = default)
    {
        var normalizedCode = productCode.Trim().ToLowerInvariant();
        var codeExists = await _context.Products
            .AsNoTracking()
            .AnyAsync(p => p.BranchId == branchId && !p.IsDeleted && p.ProductCode.ToLower() == normalizedCode, cancellationToken);

        var barcodeExists = false;
        if (!string.IsNullOrWhiteSpace(barcode))
        {
            var normalizedBarcode = barcode.Trim().ToLowerInvariant();
            barcodeExists = await _context.Products
                .AsNoTracking()
                .AnyAsync(p => p.BranchId == branchId && !p.IsDeleted && p.Barcode != null && p.Barcode.ToLower() == normalizedBarcode, cancellationToken);
        }

        return (codeExists, barcodeExists);
    }

    /// <summary>Lấy danh mục theo ID hoặc tự lấy/tạo danh mục mặc định 'Hàng hóa khác' cho gian hàng.</summary>
    public async Task<Category> GetOrCreateDefaultCategoryAsync(
        string tenantId,
        Guid? requestedCategoryId,
        CancellationToken cancellationToken = default)
    {
        if (requestedCategoryId.HasValue && requestedCategoryId.Value != Guid.Empty)
        {
            var matched = await _context.Categories
                .FirstOrDefaultAsync(c => c.Id == requestedCategoryId.Value && !c.IsDeleted, cancellationToken);
            if (matched != null)
            {
                return matched;
            }
        }

        var firstCategory = await _context.Categories
            .Where(c => !c.IsDeleted)
            .OrderBy(c => c.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (firstCategory != null)
        {
            return firstCategory;
        }

        var defaultCategory = new Category
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Name = "Hàng hóa khác",
            Description = "Danh mục mặc định cho hàng hóa thêm nhanh tại quầy POS",
            CreatedAt = DateTime.UtcNow,
            IsDeleted = false
        };
        await _context.Categories.AddAsync(defaultCategory, cancellationToken);
        return defaultCategory;
    }

    /// <summary>Thêm mới sản phẩm (kèm ĐVT gốc) và bản ghi tồn kho BranchStock ban đầu.</summary>
    public async Task AddQuickProductWithStockAsync(
        Product product,
        BranchStock? initialStock,
        CancellationToken cancellationToken = default)
    {
        await _context.Products.AddAsync(product, cancellationToken);
        if (initialStock != null)
        {
            await _context.BranchStocks.AddAsync(initialStock, cancellationToken);
        }
    }

    /// <summary>Thêm một lô tồn kho BranchStock mới vào chi nhánh.</summary>
    public async Task AddBranchStockAsync(BranchStock stock, CancellationToken cancellationToken = default)
    {
        await _context.BranchStocks.AddAsync(stock, cancellationToken);
    }

    /// <summary>Tìm dòng tồn kho trùng khóa duy nhất (BranchId, ProductId, ExpiryDate) để cộng dồn đúng chuẩn UX_BranchStocks_UniqueLot.</summary>
    public async Task<BranchStock?> FindBranchStockByLotAsync(
        Guid branchId,
        Guid productId,
        DateTime? normalizedExpiryDate,
        CancellationToken cancellationToken = default)
    {
        if (normalizedExpiryDate.HasValue)
        {
            var targetDate = normalizedExpiryDate.Value.Date;
            return await _context.BranchStocks
                .FirstOrDefaultAsync(
                    bs => bs.BranchId == branchId
                          && bs.ProductId == productId
                          && !bs.IsDeleted
                          && bs.ExpiryDate.HasValue
                          && bs.ExpiryDate.Value.Date == targetDate,
                    cancellationToken);
        }

        return await _context.BranchStocks
            .FirstOrDefaultAsync(
                bs => bs.BranchId == branchId
                      && bs.ProductId == productId
                      && !bs.IsDeleted
                      && bs.ExpiryDate == null,
                cancellationToken);
    }

    /// <summary>Lấy hoặc tạo nhà cung cấp mặc định 'NCC-NHAPNHANH' phục vụ phiếu nhập nhanh tại quầy POS.</summary>
    public async Task<Supplier> GetOrCreateQuickReceiptSupplierAsync(
        string tenantId,
        Guid branchId,
        CancellationToken cancellationToken = default)
    {
        var existing = await _context.Suppliers
            .FirstOrDefaultAsync(s => s.TenantId == tenantId && !s.IsDeleted && s.Code == "NCC-NHAPNHANH", cancellationToken);
        if (existing != null)
        {
            return existing;
        }

        var quickSupplier = new Supplier
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BranchId = branchId,
            Code = "NCC-NHAPNHANH",
            Name = "Nhập nhanh tại quầy POS",
            ContactPerson = "Quầy bán hàng",
            Phone = "0000000000",
            Status = SupplierStatus.Active,
            Note = "Nhà cung cấp mặc định cho các phiếu nhập kho nhanh tại quầy POS.",
            CreatedAt = DateTime.UtcNow,
            IsDeleted = false
        };
        await _context.Suppliers.AddAsync(quickSupplier, cancellationToken);
        return quickSupplier;
    }

    /// <summary>Tìm UserId tồn tại trong bảng Users để gắn hợp lệ khóa ngoại GoodsReceipts.ReceiverUserId.</summary>
    public async Task<string?> ResolveValidReceiverUserIdAsync(
        string tenantId,
        Guid? currentUserId,
        CancellationToken cancellationToken = default)
    {
        if (currentUserId.HasValue && currentUserId.Value != Guid.Empty)
        {
            var idText = currentUserId.Value.ToString();
            var exists = await _context.Users.AsNoTracking().AnyAsync(u => u.Id == idText && !u.IsDeleted, cancellationToken);
            if (exists)
            {
                return idText;
            }
        }

        return await _context.TenantUsers
            .AsNoTracking()
            .Where(tu => tu.TenantId == tenantId)
            .Select(tu => tu.UserId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? await _context.Users
                .AsNoTracking()
                .Where(u => u.IsActive && !u.IsDeleted)
                .Select(u => u.Id)
                .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Lưu chứng từ phiếu nhập kho nhanh (GoodsReceipts + GoodsReceiptDetails).</summary>
    public async Task AddQuickGoodsReceiptAsync(GoodsReceipt receipt, CancellationToken cancellationToken = default)
    {
        await _context.GoodsReceipts.AddAsync(receipt, cancellationToken);
    }

    /// <summary>Lấy danh sách hóa đơn có phân trang theo bộ lọc chi nhánh, khách hàng, phương thức và trạng thái.</summary>
    public async Task<IReadOnlyList<Order>> GetOrdersWithFilterAsync(
        Guid? branchId,
        Guid? customerId,
        string? paymentMethod,
        string? status,
        DateTime? fromDate,
        DateTime? toDate,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var safePageNumber = Math.Max(1, pageNumber);
        var safePageSize = Math.Clamp(pageSize, 1, 500);

        var query = BuildBaseFilterQuery(branchId, customerId, paymentMethod, status, fromDate, toDate)
            .Include(o => o.Branch)
            .Include(o => o.Customer)
            .Include(o => o.Details)
                .ThenInclude(d => d.Product)
            .AsSplitQuery();

        return await query
            .OrderByDescending(o => o.OrderDate)
            .Skip((safePageNumber - 1) * safePageSize)
            .Take(safePageSize)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Đếm tổng số hóa đơn thỏa mãn bộ lọc phục vụ phân trang (không tải các quan hệ thừa).</summary>
    public async Task<int> CountOrdersWithFilterAsync(
        Guid? branchId,
        Guid? customerId,
        string? paymentMethod,
        string? status,
        DateTime? fromDate,
        DateTime? toDate,
        CancellationToken cancellationToken = default)
    {
        var query = BuildBaseFilterQuery(branchId, customerId, paymentMethod, status, fromDate, toDate);
        return await query.CountAsync(cancellationToken);
    }

    /// <summary>Tìm 1 lô tồn kho theo chi nhánh, sản phẩm và mã lô (nếu có).</summary>
    public async Task<BranchStock?> GetBranchStockAsync(Guid branchId, Guid productId, string? batchCode, CancellationToken cancellationToken = default)
    {
        var query = _context.BranchStocks
            .Where(s => s.BranchId == branchId && s.ProductId == productId && !s.IsDeleted);

        if (!string.IsNullOrWhiteSpace(batchCode))
        {
            query = query.Where(s => s.BatchCode == batchCode);
        }

        return await query.OrderBy(s => s.Id).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Lấy danh sách hóa đơn trong khoảng thời gian phục vụ thống kê tổng hợp doanh thu (bỏ qua đơn nháp Draft).</summary>
    public async Task<IReadOnlyList<Order>> GetAllOrdersForSummaryAsync(Guid? branchId, DateTime? fromDate, DateTime? toDate, CancellationToken cancellationToken = default)
    {
        var query = _dbSet
            .AsNoTracking()
            .Where(o => !o.IsDeleted && o.Status != "Draft");

        if (branchId.HasValue && branchId.Value != Guid.Empty)
        {
            query = query.Where(o => o.BranchId == branchId.Value);
        }

        if (fromDate.HasValue)
        {
            query = query.Where(o => o.OrderDate >= fromDate.Value);
        }

        if (toDate.HasValue)
        {
            query = query.Where(o => o.OrderDate <= toDate.Value);
        }

        return await query.ToListAsync(cancellationToken);
    }

    /// <summary>Lấy danh sách đơn giữ hàng (Status=Draft) đang hoạt động của chi nhánh (lọc theo người tạo nếu có).</summary>
    public async Task<IReadOnlyList<Order>> GetActiveHoldOrdersAsync(Guid branchId, Guid? ownerUserId, CancellationToken cancellationToken = default)
    {
        var query = _dbSet
            .AsNoTracking()
            .Include(o => o.Customer)
            .Include(o => o.Details.Where(d => !d.IsDeleted))
                .ThenInclude(d => d.Product)
            .Where(o => !o.IsDeleted && o.BranchId == branchId && o.Status == "Draft" && o.PaymentStatus == "DRAFT");

        if (ownerUserId.HasValue && ownerUserId.Value != Guid.Empty)
        {
            query = query.Where(o => o.CreatedBy == ownerUserId.Value);
        }

        return await query.OrderBy(o => o.CreatedAt).ToListAsync(cancellationToken);
    }

    /// <summary>Xóa các dòng chi tiết cũ khi cập nhật giỏ của đơn giữ hàng (Draft).</summary>
    public void RemoveOrderDetails(IEnumerable<OrderDetail> details)
    {
        _context.OrderDetails.RemoveRange(details);
    }

    /// <summary>Xây dựng truy vấn lọc hóa đơn chỉ đọc (AsNoTracking) trước khi gắn Include hoặc đếm phân trang.</summary>
    private IQueryable<Order> BuildBaseFilterQuery(
        Guid? branchId,
        Guid? customerId,
        string? paymentMethod,
        string? status,
        DateTime? fromDate,
        DateTime? toDate)
    {
        var query = _dbSet
            .AsNoTracking()
            .Where(o => !o.IsDeleted);

        if (branchId.HasValue && branchId.Value != Guid.Empty)
        {
            query = query.Where(o => o.BranchId == branchId.Value);
        }

        if (customerId.HasValue && customerId.Value != Guid.Empty)
        {
            query = query.Where(o => o.CustomerId == customerId.Value);
        }

        if (!string.IsNullOrWhiteSpace(paymentMethod))
        {
            var normalizedPaymentMethod = paymentMethod.Trim().ToUpper();
            if (normalizedPaymentMethod is "DEBT" or "CREDIT")
            {
                query = query.Where(o =>
                    o.PaymentMethod.ToUpper() == "DEBT"
                    || o.PaymentMethod.ToUpper() == "CREDIT"
                    || (o.PaymentMethod.ToUpper() == "MIXED"
                        && o.PaymentSplitsJson != null
                        && (o.PaymentSplitsJson.ToUpper().Contains("CREDIT")
                            || o.PaymentSplitsJson.ToUpper().Contains("DEBT"))));
            }
            else if (normalizedPaymentMethod is "BANK" or "VIETQR" or "TRANSFER")
            {
                query = query.Where(o =>
                    o.PaymentMethod.ToUpper() == "BANK"
                    || o.PaymentMethod.ToUpper() == "VIETQR"
                    || o.PaymentMethod.ToUpper() == "TRANSFER"
                    || (o.PaymentMethod.ToUpper() == "MIXED"
                        && o.PaymentSplitsJson != null
                        && (o.PaymentSplitsJson.ToUpper().Contains("BANK")
                            || o.PaymentSplitsJson.ToUpper().Contains("VIETQR"))));
            }
            else if (normalizedPaymentMethod == "CASH")
            {
                query = query.Where(o =>
                    o.PaymentMethod.ToUpper() == "CASH"
                    || (o.PaymentMethod.ToUpper() == "MIXED"
                        && o.PaymentSplitsJson != null
                        && o.PaymentSplitsJson.ToUpper().Contains("CASH")));
            }
            else
            {
                query = query.Where(o => o.PaymentMethod.ToUpper() == normalizedPaymentMethod);
            }
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalizedStatus = status.Trim().ToUpper();
            query = query.Where(o => o.Status.ToUpper() == normalizedStatus);
        }
        else
        {
            // Không hiển thị đơn giữ hàng tạm (Draft) trên danh sách hóa đơn chính
            query = query.Where(o => o.Status != "Draft");
        }

        if (fromDate.HasValue)
        {
            query = query.Where(o => o.OrderDate >= fromDate.Value);
        }

        if (toDate.HasValue)
        {
            query = query.Where(o => o.OrderDate <= toDate.Value);
        }

        return query;
    }
}
