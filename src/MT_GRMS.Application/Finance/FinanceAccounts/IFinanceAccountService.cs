namespace MT_GRMS.Application.Finance.FinanceAccounts;

/// <summary>
/// Hợp đồng dịch vụ quản lý Tài khoản ngân hàng (VietQR/SePay) và hai Két (Till/Safe) theo chi nhánh.
/// </summary>
public interface IFinanceAccountService
{
    Task<List<FinanceAccountDto>> GetAllAsync(Guid? branchId, CancellationToken ct = default);

    Task<SepayTransactionPageDto> GetSepayTransactionsAsync(
        Guid? branchId,
        Guid? financeAccountId,
        int page,
        int pageSize,
        CancellationToken ct = default);

    Task<FinanceAccountOpResult<VietQrAccountDto>> GetVietQrDefaultAsync(
        Guid? effectiveBranchId,
        CancellationToken ct = default);

    Task<FinanceAccountOpResult<FinanceAccountDto>> CreateAsync(
        SaveFinanceAccountRequest request,
        CancellationToken ct = default);

    Task<FinanceAccountOpResult<FinanceAccountDto>> UpdateAsync(
        Guid id,
        SaveFinanceAccountRequest request,
        CancellationToken ct = default);

    Task<FinanceAccountOpResult<bool>> DeleteAsync(Guid id, CancellationToken ct = default);

    Task<FinanceAccountOpResult<bool>> SetStatusAsync(
        Guid id,
        SetFinanceAccountStatusRequest request,
        CancellationToken ct = default);

    Task<FinanceAccountOpResult<SepayConnectionDto>> ConnectSepayAsync(
        Guid id,
        ConnectSepayRequest request,
        string fallbackWebhookUrl,
        CancellationToken ct = default);

    Task<FinanceAccountOpResult<bool>> DisconnectSepayAsync(Guid id, CancellationToken ct = default);

    Task<FinanceAccountOpResult<bool>> ResumeSepayAsync(Guid id, CancellationToken ct = default);

    Task<FinanceAccountOpResult<SepayConnectionDto>> VerifySepayAsync(Guid id, CancellationToken ct = default);
}
