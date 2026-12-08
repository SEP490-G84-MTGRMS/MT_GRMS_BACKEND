namespace MT_GRMS.Application.Finance.FinanceAccounts;

/// <summary>
/// Hợp đồng dịch vụ quản lý Tài khoản ngân hàng (VietQR/SePay, theo chi nhánh hoặc dùng chung toàn cửa hàng)
/// và hai Két vật lý (Két quầy / Két sắt) cố định 1-1 theo chi nhánh.
/// </summary>
public interface IFinanceAccountService
{
    /// <summary>Lấy danh sách tài khoản ngân hàng và két quỹ (Till/Safe) của gian hàng, có thể lọc theo chi nhánh.</summary>
    Task<List<FinanceAccountDto>> GetAllAsync(Guid? branchId, CancellationToken ct = default);

    /// <summary>Lấy lịch sử giao dịch chuyển khoản SePay có phân trang theo chi nhánh hoặc tài khoản ngân hàng.</summary>
    Task<SepayTransactionPageDto> GetSepayTransactionsAsync(
        SepayTransactionQuery query,
        CancellationToken ct = default);

    /// <summary>Lấy tài khoản ngân hàng mặc định dùng để sinh mã VietQR cho chi nhánh hiện tại.</summary>
    Task<VietQrAccountDto> GetVietQrDefaultAsync(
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

    /// <summary>Kết nối tài khoản ngân hàng với SePay bằng API Token, xác thực số tài khoản và sinh Webhook Secret.</summary>
    Task<SepayConnectionDto> ConnectSepayAsync(
        Guid id,
        ConnectSepayRequest request,
        string fallbackWebhookUrl,
        CancellationToken ct = default);

    /// <summary>Tạm ngắt kết nối tự động SePay của tài khoản ngân hàng (chuyển về đối soát thủ công, giữ cấu hình cũ).</summary>
    Task DisconnectSepayAsync(Guid id, CancellationToken ct = default);

    /// <summary>Khôi phục lại kết nối tự động SePay cho tài khoản đã tạm ngắt trước đó.</summary>
    Task ResumeSepayAsync(Guid id, CancellationToken ct = default);

    /// <summary>Kiểm tra lại trạng thái kết nối thực tế giữa tài khoản ngân hàng và API SePay.</summary>
    Task<SepayConnectionDto> VerifySepayAsync(Guid id, CancellationToken ct = default);
}
