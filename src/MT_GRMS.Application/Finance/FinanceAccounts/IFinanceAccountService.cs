namespace MT_GRMS.Application.Finance.FinanceAccounts;

/// <summary>
/// Hợp đồng dịch vụ quản lý Tài khoản ngân hàng (VietQR động, theo chi nhánh hoặc dùng chung toàn cửa hàng)
/// và hai Két vật lý (Két quầy / Két sắt) cố định 1-1 theo chi nhánh.
/// </summary>
public interface IFinanceAccountService
{
    /// <summary>Lấy danh sách tài khoản ngân hàng và két quỹ (Till/Safe) của gian hàng, có thể lọc theo chi nhánh.</summary>
    Task<List<FinanceAccountDto>> GetAllAsync(Guid? branchId, CancellationToken ct = default);

    /// <summary>Lấy tài khoản ngân hàng mặc định dùng để sinh mã VietQR cho chi nhánh hiện tại.</summary>
    Task<VietQrAccountDto> GetVietQrDefaultAsync(
        Guid? effectiveBranchId,
        CancellationToken ct = default);

    /// <summary>Lấy danh sách tài khoản ngân hàng đang hoạt động (chi nhánh hiện tại + dùng chung toàn cửa hàng) cho dropdown POS.</summary>
    Task<List<VietQrOptionDto>> GetVietQrOptionsAsync(
        Guid? effectiveBranchId,
        CancellationToken ct = default);

    /// <summary>Tạo mới tài khoản ngân hàng hoặc két quỹ chi nhánh kèm kiểm tra ràng buộc duy nhất.</summary>
    Task<FinanceAccountDto> CreateAsync(
        SaveFinanceAccountRequest request,
        CancellationToken ct = default);

    /// <summary>Khởi tạo két sắt và két quầy mặc định cho chi nhánh nếu chưa có.</summary>
    Task<EnsureBranchFundsResultDto> EnsureBranchFundsAsync(
        Guid branchId,
        CancellationToken ct = default);

    /// <summary>Cập nhật thông tin tài khoản ngân hàng hoặc két quỹ (chặn sửa định danh nếu đã phát sinh giao dịch).</summary>
    Task<FinanceAccountDto> UpdateAsync(
        Guid id,
        SaveFinanceAccountRequest request,
        CancellationToken ct = default);

    /// <summary>Đổi tên hiển thị của tài khoản ngân hàng hoặc két quỹ.</summary>
    Task<FinanceAccountDto> RenameAsync(
        Guid id,
        RenameFinanceAccountRequest request,
        CancellationToken ct = default);

    /// <summary>Xóa mềm tài khoản ngân hàng hoặc két quỹ khi chưa phát sinh giao dịch liên quan.</summary>
    Task DeleteAsync(Guid id, CancellationToken ct = default);

    /// <summary>Bật hoặc tắt trạng thái hoạt động của tài khoản ngân hàng / két quỹ.</summary>
    Task<string> SetStatusAsync(
        Guid id,
        SetFinanceAccountStatusRequest request,
        CancellationToken ct = default);

    /// <summary>Đặt một tài khoản ngân hàng đang hoạt động của chi nhánh làm mặc định nhận VietQR tại POS (không tạm ngưng tài khoản khác).</summary>
    Task<string> SetDefaultVietQrAsync(
        Guid id,
        CancellationToken ct = default);
}
