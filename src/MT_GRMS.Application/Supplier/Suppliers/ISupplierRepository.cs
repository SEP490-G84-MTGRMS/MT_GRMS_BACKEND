using MT_GRMS.Application.Common;
using MT_GRMS.Application.Suppliers.Dtos;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Suppliers;

public interface ISupplierRepository : IRepository<Supplier>
{
    /// <summary>Trả lý do không được xóa; null nghĩa là chưa có dữ liệu tham chiếu.</summary>
    Task<string?> GetDeletionBlockReasonAsync(Guid supplierId, CancellationToken cancellationToken = default);
    /// <summary>Chặn trùng SĐT chuẩn hóa trong cùng chi nhánh; bỏ qua bản ghi đang sửa.</summary>
    Task<bool> ExistsByPhoneAsync(string phone, Guid? branchId, Guid? excludeSupplierId = null, CancellationToken cancellationToken = default);

    /// <summary>Kiểm tra MST trong cùng chi nhánh, cho phép cùng đối tác có hồ sơ ở chi nhánh khác.</summary>
    Task<bool> ExistsByTaxCodeInBranchAsync(string taxCode, Guid? branchId, Guid? excludeSupplierId = null, CancellationToken cancellationToken = default);

    /// <summary>Kiểm tra chi nhánh hoạt động thuộc tenant hiện tại trước khi tạo NCC.</summary>
    Task<bool> IsActiveBranchAsync(Guid branchId, CancellationToken cancellationToken = default);

    /// <summary>Lấy lịch sử công nợ cho các NCC trên trang; repository thực tế nạp kèm phiếu nhập để tính tuổi nợ.</summary>
    async Task<IReadOnlyList<SupplierDebtHistory>> GetLedgersForSuppliersAsync(
        IReadOnlyCollection<Guid> supplierIds, CancellationToken cancellationToken = default)
    {
        var result = new List<SupplierDebtHistory>();
        foreach (var id in supplierIds)
            result.AddRange(await GetAllLedgersForSupplierAsync(id, cancellationToken));
        return result;
    }

    /// <summary>Tìm nhà cung cấp theo ID; query filter của DbContext giới hạn tenant và bỏ bản ghi đã xóa mềm.</summary>
    Task<Supplier?> GetByIdWithDetailsAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>Kiểm tra mã nhà cung cấp đã tồn tại trong phạm vi dữ liệu tenant hiện tại.</summary>
    Task<bool> ExistsByCodeAsync(string code, CancellationToken cancellationToken = default);
    /// <summary>Kiểm tra MST đã tồn tại, có thể bỏ qua NCC đang được cập nhật.</summary>
    Task<bool> ExistsByTaxCodeAsync(string taxCode, Guid? excludeSupplierId = null, CancellationToken cancellationToken = default)
        => Task.FromResult(false);
    /// <summary>Khóa tạo NCC theo tenant trong transaction, tránh sinh trùng mã khi có nhiều request.</summary>
    Task AcquireCreationLockAsync(CancellationToken cancellationToken = default);
    /// <summary>Đếm NCC đã tạo trong ngày UTC của tenant, kể cả bản ghi xóa mềm, để hỗ trợ sinh mã.</summary>
    Task<int> CountTodayAsync(CancellationToken cancellationToken = default);
    /// <summary>Lọc NCC theo điều kiện, đếm tổng kết quả rồi lấy một trang sắp xếp mới nhất trước.</summary>
    Task<(IReadOnlyList<Supplier> Items, int TotalCount)> GetPagedListAsync(
        string? searchTerm,
        SupplierStatus? status,
        Guid? categoryId,
        int pageIndex,
        int pageSize,
        string? code = null,
        string? name = null,
        string? contactPerson = null,
        string? phone = null,
        List<Guid>? supplierIds = null,
        List<Guid>? productIds = null,
        List<string>? contactPersons = null,
        List<string>? phones = null,
        List<string>? codes = null,
        List<string>? names = null,
        string? category = null,
        CancellationToken cancellationToken = default,
        Guid? branchId = null);

    /// <summary>Lấy gợi ý tìm kiếm theo từ khóa; kết quả gồm các nhóm được repository hỗ trợ.</summary>
    Task<SupplierSearchSuggestionsDto> GetSearchSuggestionsAsync(
        string query,
        int limit = 10,
        CancellationToken cancellationToken = default);

    /// <summary>Kiểm tra NCC có lịch sử thuộc một loại chứng từ để bảo vệ việc đổi loại NCC.</summary>
    Task<bool> HasLedgerTransactionsAsync(Guid supplierId, APDocType docType, CancellationToken cancellationToken = default);
    /// <summary>Tìm giao dịch đã ghi theo khóa idempotency để tránh cộng hoặc trừ công nợ lần nữa.</summary>
    Task<SupplierDebtHistory?> GetLedgerByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default);
    /// <summary>Đưa dòng công nợ mới vào DbContext; unit of work sẽ lưu thay đổi xuống database.</summary>
    Task AddLedgerAsync(SupplierDebtHistory ledger, CancellationToken cancellationToken = default);
    /// <summary>Lọc lịch sử theo NCC, khoảng thời gian và loại chứng từ rồi đếm tổng và phân trang.</summary>
    Task<(IReadOnlyList<SupplierDebtHistory> Items, int TotalCount)> GetPagedLedgerAsync(
        Guid supplierId,
        DateTime? fromDate,
        DateTime? toDate,
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default,
        APDocType? docType = null);

    /// <summary>Đếm chứng từ theo tiền tố để hỗ trợ sinh mã phiếu thanh toán.</summary>
    Task<int> CountLedgersByDocNoPrefixAsync(string docNoPrefix, CancellationToken cancellationToken = default);

    /// <summary>Đọc toàn bộ lịch sử của một NCC theo thứ tự thời gian để tính dư nợ và phân bổ thanh toán.</summary>
    Task<IReadOnlyList<SupplierDebtHistory>> GetAllLedgersForSupplierAsync(
        Guid supplierId,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<SupplierDebtHistory>>(Array.Empty<SupplierDebtHistory>());

    /// <summary>Lấy ngày đến hạn của các phiếu nhập COMPLETED theo mã chứng từ và nhà cung cấp.</summary>
    Task<IReadOnlyDictionary<string, DateTime?>> GetConfirmedGrnDueDatesByCodesAsync(
        Guid supplierId,
        IEnumerable<string> grnCodes,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyDictionary<string, DateTime?>>(new Dictionary<string, DateTime?>());

    /// <summary>Lấy lịch sử phiếu nhập không còn DRAFT của NCC, có thể giới hạn chi nhánh và phân trang.</summary>
    Task<(IReadOnlyList<SupplierTransactionDto> Items, int TotalCount)> GetPagedTransactionsAsync(
        Guid supplierId,
        Guid? branchId,
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default)
        => Task.FromResult<(IReadOnlyList<SupplierTransactionDto>, int)>((Array.Empty<SupplierTransactionDto>(), 0));
}
