namespace MT_GRMS.Application.Finance.FinanceAccounts;

/// <summary>
/// Hợp đồng dịch vụ quản lý Tài khoản ngân hàng (VietQR/SePay, theo chi nhánh hoặc dùng chung toàn cửa hàng)
/// và hai Két vật lý (Két quầy / Két sắt) cố định 1-1 theo chi nhánh.
/// </summary>
public interface IFinanceAccountService
{
    Task<List<FinanceAccountDto>> GetAllAsync(Guid? branchId, CancellationToken ct = default);

    Task<SepayTransactionPageDto> GetSepayTransactionsAsync(
        SepayTransactionQuery query,
        CancellationToken ct = default);

    Task<VietQrAccountDto> GetVietQrDefaultAsync(
        Guid? effectiveBranchId,
        CancellationToken ct = default);

    Task<FinanceAccountDto> CreateAsync(
        SaveFinanceAccountRequest request,
        CancellationToken ct = default);

    Task<EnsureBranchFundsResultDto> EnsureBranchFundsAsync(
        Guid branchId,
        CancellationToken ct = default);

    Task<FinanceAccountDto> UpdateAsync(
        Guid id,
        SaveFinanceAccountRequest request,
        CancellationToken ct = default);

    Task<FinanceAccountDto> RenameAsync(
        Guid id,
        RenameFinanceAccountRequest request,
        CancellationToken ct = default);

    Task DeleteAsync(Guid id, CancellationToken ct = default);

    Task<string> SetStatusAsync(
        Guid id,
        SetFinanceAccountStatusRequest request,
        CancellationToken ct = default);

    Task<SepayConnectionDto> ConnectSepayAsync(
        Guid id,
        ConnectSepayRequest request,
        string fallbackWebhookUrl,
        CancellationToken ct = default);

    Task DisconnectSepayAsync(Guid id, CancellationToken ct = default);

    Task ResumeSepayAsync(Guid id, CancellationToken ct = default);

    Task<SepayConnectionDto> VerifySepayAsync(Guid id, CancellationToken ct = default);
}
