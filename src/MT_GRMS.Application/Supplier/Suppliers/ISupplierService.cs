using MT_GRMS.Application.Common;
using MT_GRMS.Application.Suppliers.Dtos;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Suppliers;

public interface ISupplierService
{
    /// <summary>Kiểm tra bộ lọc, lấy danh sách phân trang, tính công nợ theo quyền và map sang SupplierSummaryDto.</summary>
    Task<PagedResult<SupplierSummaryDto>> GetSuppliersAsync(SupplierQueryFilter filter, CancellationToken cancellationToken = default);
    /// <summary>Lấy chi tiết nhà cung cấp theo ID, kiểm tra quyền xem và ẩn công nợ với người không phải Owner/Admin.</summary>
    Task<SupplierDetailDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>Kiểm tra quyền và dữ liệu, sinh mã nếu thiếu, kiểm tra trùng mã/MST, lưu NCC rồi trả DTO chi tiết.</summary>
    Task<SupplierDetailDto> CreateSupplierAsync(CreateSupplierCommand command, CancellationToken cancellationToken = default);
    /// <summary>Validate và cập nhật đầy đủ hồ sơ; ngăn thu hẹp loại NCC nếu đã có giao dịch không phù hợp.</summary>
    Task<SupplierDetailDto> UpdateSupplierAsync(Guid id, UpdateSupplierCommand command, CancellationToken cancellationToken = default);
    /// <summary>Validate và cập nhật thông tin cơ bản, giữ nguyên dữ liệu ngân hàng và các trường không thuộc yêu cầu.</summary>
    Task<SupplierDetailDto> UpdateBasicSupplierAsync(Guid id, UpdateBasicSupplierCommand command, CancellationToken cancellationToken = default);
    /// <summary>Kiểm tra quyền và dữ liệu ngân hàng rồi cập nhật tài khoản của nhà cung cấp.</summary>
    Task<SupplierDetailDto> UpdateBankAsync(Guid id, UpdateSupplierBankCommand command, CancellationToken cancellationToken = default);
    /// <summary>Kiểm tra quyền, thông tin hóa đơn và trùng MST trước khi cập nhật hồ sơ VAT.</summary>
    Task<SupplierDetailDto> UpdateVatAsync(Guid id, UpdateSupplierVatCommand command, CancellationToken cancellationToken = default);
    /// <summary>Kiểm tra quyền và trạng thái hợp lệ trước khi đổi trạng thái hoạt động của NCC.</summary>
    Task<SupplierDetailDto> UpdateStatusAsync(Guid id, UpdateSupplierStatusRequest request, CancellationToken cancellationToken = default);
    /// <summary>Chỉ cho Owner/Admin xóa mềm nhà cung cấp chưa có lịch sử giao dịch.</summary>
    Task DeleteSupplierAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Lấy gợi ý tìm kiếm theo từ khóa; kết quả gồm các nhóm được repository hỗ trợ.</summary>
    Task<SupplierSearchSuggestionsDto> GetSearchSuggestionsAsync(string query, int limit = 10, CancellationToken cancellationToken = default);

    /// <summary>Tính tổng hợp công nợ hiện tại và phân nhóm tuổi nợ của nhà cung cấp từ SupplierDebtHistories.</summary>
    Task<SupplierApSummaryDto> GetApSummaryAsync(Guid supplierId, CancellationToken cancellationToken = default);

    /// <summary>Lấy sổ cái lịch sử công nợ (nhập hàng, thanh toán, trả hàng nhập, hủy phiếu nhập) có phân trang.</summary>
    Task<PagedResult<SupplierAPLedgerDto>> GetAPLedgerAsync(
        Guid supplierId,
        DateTime? fromDate,
        DateTime? toDate,
        int pageIndex = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default,
        string? docType = null);

    /// <summary>Ghi nhận giao dịch công nợ thủ công (trả nợ NCC, chiết khấu thanh toán, điều chỉnh công nợ) và đồng bộ Cashbook nếu thanh toán tiền mặt/chuyển khoản.</summary>
    Task<SupplierAPLedgerDto> RecordAPTransactionAsync(
        RecordAPTransactionCommand command,
        CancellationToken cancellationToken = default);

    /// <summary>Lấy danh sách phiếu nhập hàng còn dư nợ thực tế của nhà cung cấp để phân bổ khi thanh toán công nợ.</summary>
    Task<List<SupplierOpenBillDto>> GetOpenBillsAsync(
        Guid supplierId,
        CancellationToken cancellationToken = default);

    /// <summary>Lấy lịch sử phiếu nhập hàng (GoodsReceipts) của nhà cung cấp có phân trang.</summary>
    Task<PagedResult<SupplierTransactionDto>> GetTransactionsAsync(
        Guid supplierId,
        int pageIndex = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default);
}
