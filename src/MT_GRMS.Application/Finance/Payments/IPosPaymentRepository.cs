using System;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;

namespace MT_GRMS.Application.Finance.Payments;

/// <summary>
/// Repository đọc dữ liệu thanh toán VietQR & trạng thái đơn phục vụ màn Bán hàng POS.
/// </summary>
public interface IPosPaymentRepository
{
    /// <summary>Lấy thông tin gian hàng (Tenant) theo mã gian hàng.</summary>
    Task<Tenant?> GetTenantByIdAsync(string tenantId, CancellationToken cancellationToken = default);

    /// <summary>Lấy thông tin chi nhánh theo ID và TenantId.</summary>
    Task<Branch?> GetBranchByIdAsync(string tenantId, Guid branchId, CancellationToken cancellationToken = default);

    /// <summary>Lấy đơn hàng theo mã đơn tại một chi nhánh cụ thể để kiểm tra tài khoản QR.</summary>
    Task<Order?> GetOrderByCodeInBranchAsync(string tenantId, Guid branchId, string orderCode, CancellationToken cancellationToken = default);

    /// <summary>Lấy tài khoản ngân hàng (FinanceAccount) nhận VietQR thuộc chi nhánh hiện tại hoặc dùng chung toàn cửa hàng.</summary>
    Task<FinanceAccount?> GetBranchBankAccountAsync(
        string tenantId,
        Guid branchId,
        Guid financeAccountId,
        bool requireActive,
        CancellationToken cancellationToken = default);

    /// <summary>Lấy tài khoản ngân hàng đang hoạt động dự phòng (ưu tiên chi nhánh hiện tại rồi đến dùng chung toàn cửa hàng).</summary>
    Task<FinanceAccount?> GetFallbackBankAccountAsync(
        string tenantId,
        Guid branchId,
        CancellationToken cancellationToken = default);

    /// <summary>Tìm đơn hàng theo mã đơn (hỗ trợ cả dạng có/không có tiền tố HD) phục vụ polling thanh toán.</summary>
    Task<Order?> FindOrderByCodeAsync(string normalizedOrderCode, CancellationToken cancellationToken = default);
}
