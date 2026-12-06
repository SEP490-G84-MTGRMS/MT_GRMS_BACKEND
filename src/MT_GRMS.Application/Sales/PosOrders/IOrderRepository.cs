using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.Supplier;

namespace MT_GRMS.Application.PosOrders;

public interface IOrderRepository : IRepository<Order>
{
    Task<Branch?> GetBranchByIdAsync(Guid branchId, CancellationToken cancellationToken = default);
    Task<Customer?> GetCustomerByIdAsync(Guid customerId, CancellationToken cancellationToken = default);
    Task<Dictionary<Guid, Product>> GetProductsByIdsAsync(IEnumerable<Guid> productIds, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BranchStock>> GetBranchStocksForProductFefoAsync(Guid branchId, Guid productId, CancellationToken cancellationToken = default);
    Task<BranchStock?> GetBranchStockByIdAsync(Guid branchId, Guid productId, Guid batchId, CancellationToken cancellationToken = default);

    Task<Order?> GetOrderWithDetailsAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Order>> GetOrdersWithFilterAsync(
        Guid? branchId,
        Guid? customerId,
        string? paymentMethod,
        string? status,
        DateTime? fromDate,
        DateTime? toDate,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken = default);
    Task<int> CountOrdersWithFilterAsync(
        Guid? branchId,
        Guid? customerId,
        string? paymentMethod,
        string? status,
        DateTime? fromDate,
        DateTime? toDate,
        CancellationToken cancellationToken = default);

    /// <summary>Lấy chi tiết đơn hàng kèm khóa dòng (FOR UPDATE) để chống xung đột xác nhận thanh toán.</summary>
    Task<Order?> GetOrderWithDetailsForUpdateAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Lấy danh mục sản phẩm đang bán tại quầy POS trực tiếp từ Products + ProductUnits + BranchStocks.</summary>
    Task<(IReadOnlyList<Product> Products, IReadOnlyList<BranchStock> Stocks, int TotalCount)> GetPosProductsPagedAsync(
        Guid branchId,
        string? searchTerm,
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default);

    /// <summary>Tra cứu sản phẩm bán tại quầy theo mã vạch / SKU (khớp cả Product và ProductUnit) kèm tồn BranchStocks.</summary>
    Task<(Product? Product, IReadOnlyList<BranchStock> Stocks)> GetPosProductByBarcodeAsync(
        Guid branchId,
        string barcode,
        CancellationToken cancellationToken = default);

    /// <summary>Tìm sản phẩm mẫu cùng mã vạch/SKU ở chi nhánh khác trong gian hàng để gợi ý khi thêm nhanh tại quầy.</summary>
    Task<Product?> FindProductTemplateByBarcodeInTenantAsync(
        string barcode,
        CancellationToken cancellationToken = default);

    /// <summary>Kiểm tra trùng mã hàng hoặc mã vạch trong phạm vi một chi nhánh.</summary>
    Task<(bool CodeExists, bool BarcodeExists)> ExistsProductCodeOrBarcodeInBranchAsync(
        Guid branchId,
        string productCode,
        string? barcode,
        CancellationToken cancellationToken = default);

    /// <summary>Lấy danh mục theo ID hoặc lấy/tạo danh mục mặc định của gian hàng cho chức năng thêm nhanh tại quầy.</summary>
    Task<Category> GetOrCreateDefaultCategoryAsync(
        string tenantId,
        Guid? requestedCategoryId,
        CancellationToken cancellationToken = default);

    /// <summary>Thêm nhanh sản phẩm mới (kèm ĐVT cơ bản) và lô tồn kho BranchStock ban đầu nếu có.</summary>
    Task AddQuickProductWithStockAsync(
        Product product,
        BranchStock? initialStock,
        CancellationToken cancellationToken = default);

    /// <summary>Thêm 1 lô tồn kho BranchStock mới khi nhập nhanh tại quầy cho sản phẩm đã có.</summary>
    Task AddBranchStockAsync(BranchStock stock, CancellationToken cancellationToken = default);

    /// <summary>Tìm dòng tồn kho trùng khóa duy nhất (BranchId, ProductId, ExpiryDate) để cộng dồn khi nhập nhanh POS.</summary>
    Task<BranchStock?> FindBranchStockByLotAsync(
        Guid branchId,
        Guid productId,
        DateTime? normalizedExpiryDate,
        CancellationToken cancellationToken = default)
        => Task.FromResult<BranchStock?>(null);

    /// <summary>Lấy hoặc tạo nhà cung cấp mặc định 'NCC-NHAPNHANH' phục vụ phiếu nhập nhanh GoodsReceipts.</summary>
    Task<Supplier> GetOrCreateQuickReceiptSupplierAsync(
        string tenantId,
        Guid branchId,
        CancellationToken cancellationToken = default);

    /// <summary>Tìm UserId tồn tại trong bảng Users để gắn khóa ngoại GoodsReceipts.ReceiverUserId.</summary>
    Task<string?> ResolveValidReceiverUserIdAsync(
        string tenantId,
        Guid? currentUserId,
        CancellationToken cancellationToken = default);

    /// <summary>Lưu chứng từ phiếu nhập kho nhanh (GoodsReceipts + GoodsReceiptDetails).</summary>
    Task AddQuickGoodsReceiptAsync(GoodsReceipt receipt, CancellationToken cancellationToken = default);

    Task<BranchStock?> GetBranchStockAsync(Guid branchId, Guid productId, string? batchCode, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Order>> GetAllOrdersForSummaryAsync(Guid? branchId, DateTime? fromDate, DateTime? toDate, CancellationToken cancellationToken = default);
}
