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
}
