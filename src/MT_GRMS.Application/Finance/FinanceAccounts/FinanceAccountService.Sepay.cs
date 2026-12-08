using System.Text.Json;
using FluentValidation;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Finance.FinanceAccounts;

/// <summary>
/// Phần tích hợp SePay cho FinanceAccountService: kết nối token, chuyển thủ công (Paused), bật lại và kiểm tra kết nối.
/// Mọi hàm đều yêu cầu quyền Chủ cửa hàng và trả thông báo tiếng Việt thân thiện, không rò rỉ lỗi kỹ thuật thô.
/// </summary>
public partial class FinanceAccountService
{
    /// <summary>Xác thực API Token với SePay, lưu mã hóa theo Tenant và bật chế độ đối soát tự động cho tài khoản ngân hàng.</summary>
    public async Task<SepayConnectionDto> ConnectSepayAsync(
        Guid id,
        ConnectSepayRequest request,
        string fallbackWebhookUrl,
        CancellationToken ct = default)
    {
        RequireOwner();
        await _sepayValidator.ValidateAndThrowAsync(request, ct);

        var account = await RequireBankAccountAsync(id, ct);
        var tenant = await _repo.GetTenantByIdAsync(account.TenantId, ct)
            ?? throw new NotFoundException("Không tìm thấy thông tin cửa hàng.");

        var trimmedToken = request.ApiToken.Trim();
        await VerifyWithSepayOrThrowAsync(account, trimmedToken, syncTenantFlag: false, isResume: false, ct);

        if (account.BranchId.HasValue)
            await EnsureOtherBranchBanksZeroBalanceAsync(account.BranchId.Value, account.Id, ct);

        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            tenant.SepayApiKeyEncrypted = _sepayGateway.ProtectApiToken(trimmedToken);
            if (string.IsNullOrWhiteSpace(tenant.SepayWebhookSecret))
                tenant.SepayWebhookSecret = Convert.ToHexString(Guid.NewGuid().ToByteArray());
            tenant.IsSepayEnabled = true;

            account.SepayConnectionStatus = SepayConnectionStatus.Connected;
            account.SepayLastVerifiedAtUtc = DateTime.UtcNow;
            account.SepayLastError = null;
            account.IsActive = true;
            account.IsDefaultForVietQr = account.BranchId.HasValue;
            account.UpdatedAt = DateTime.UtcNow;

            if (account.BranchId.HasValue)
            {
                await DeactivateOtherBranchBanksAsync(account.Id, account.BranchId.Value, token);
                await BindBranchBankAsync(account.BranchId.Value, account.Id, token);
            }

            await _unitOfWork.SaveChangesAsync(token);
        }, ct);

        var webhookUrl = _sepayGateway.ResolvePublicWebhookUrl(fallbackWebhookUrl);
        return new SepayConnectionDto(
            SepayConnectionStatus.Connected.ToString(),
            account.SepayLastVerifiedAtUtc,
            null,
            webhookUrl,
            tenant.SepayWebhookSecret);
    }

    /// <summary>Tạm ngưng đối soát tự động SePay (chuyển sang VietQR thủ công nhưng vẫn giữ cấu hình để bật lại).</summary>
    public async Task DisconnectSepayAsync(Guid id, CancellationToken ct = default)
    {
        RequireOwner();
        var account = await RequireBankAccountAsync(id, ct);

        var wasConfigured = account.SepayConnectionStatus is SepayConnectionStatus.Connected or SepayConnectionStatus.Paused
            || account.SepayLastVerifiedAtUtc.HasValue;

        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            // Giữ lại cấu hình đã xác minh ở trạng thái Tạm ngưng để có thể bật lại bằng 1 click
            account.SepayConnectionStatus = wasConfigured
                ? SepayConnectionStatus.Paused
                : SepayConnectionStatus.NotConfigured;
            account.SepayLastError = null;
            account.UpdatedAt = DateTime.UtcNow;

            await SyncTenantSepayFlagIfNoOtherConnectedAsync(account.TenantId, account.Id, token);

            if (!account.IsActive)
            {
                var linkedBranches = await _repo.GetBranchesLinkedToBankAsync(account.Id, token);
                foreach (var branch in linkedBranches) branch.CurrentBankFinanceAccountId = null;
            }

            await _unitOfWork.SaveChangesAsync(token);
        }, ct);
    }

    /// <summary>Xác minh lại token đã lưu và bật lại chế độ đối soát tự động SePay cho tài khoản ngân hàng.</summary>
    public async Task ResumeSepayAsync(Guid id, CancellationToken ct = default)
    {
        RequireOwner();
        var account = await RequireBankAccountAsync(id, ct);
        var tenant = await _repo.GetTenantByIdAsync(account.TenantId, ct)
            ?? throw new NotFoundException("Không tìm thấy thông tin cửa hàng.");

        if (string.IsNullOrWhiteSpace(tenant.SepayApiKeyEncrypted) ||
            account.SepayConnectionStatus is not (SepayConnectionStatus.Paused or SepayConnectionStatus.Connected))
        {
            throw new BusinessException(
                "SEPAY_TOKEN_REQUIRED",
                "Tài khoản chưa có cấu hình SePay được lưu. Vui lòng kết nối lại bằng mã kết nối SePay.");
        }

        var storedToken = _sepayGateway.UnprotectApiToken(tenant.SepayApiKeyEncrypted);
        if (string.IsNullOrWhiteSpace(storedToken))
        {
            throw new BusinessException(
                "SEPAY_TOKEN_REQUIRED",
                "Không thể đọc mã kết nối SePay đã lưu. Vui lòng nhập lại mã kết nối mới.");
        }

        await VerifyWithSepayOrThrowAsync(account, storedToken, syncTenantFlag: true, isResume: true, ct);

        if (account.BranchId.HasValue)
            await EnsureOtherBranchBanksZeroBalanceAsync(account.BranchId.Value, account.Id, ct);

        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            tenant.IsSepayEnabled = true;
            tenant.UpdatedAt = DateTime.UtcNow;
            account.SepayConnectionStatus = SepayConnectionStatus.Connected;
            account.SepayLastVerifiedAtUtc = DateTime.UtcNow;
            account.SepayLastError = null;
            account.IsActive = true;
            account.IsDefaultForVietQr = account.BranchId.HasValue;
            account.UpdatedAt = DateTime.UtcNow;

            if (account.BranchId.HasValue)
            {
                await DeactivateOtherBranchBanksAsync(account.Id, account.BranchId.Value, token);
                await BindBranchBankAsync(account.BranchId.Value, account.Id, token);
            }

            await _unitOfWork.SaveChangesAsync(token);
        }, ct);
    }

    /// <summary>Kiểm tra kết nối thực tế giữa tài khoản ngân hàng hiện tại với API SePay.</summary>
    public async Task<SepayConnectionDto> VerifySepayAsync(Guid id, CancellationToken ct = default)
    {
        RequireOwner();
        var account = await RequireBankAccountAsync(id, ct);
        var tenant = await _repo.GetTenantByIdAsync(account.TenantId, ct)
            ?? throw new NotFoundException("Không tìm thấy thông tin cửa hàng.");

        var storedToken = _sepayGateway.UnprotectApiToken(tenant.SepayApiKeyEncrypted);
        if (string.IsNullOrWhiteSpace(storedToken))
        {
            const string missingMsg = "Chưa có mã kết nối SePay hợp lệ được lưu. Vui lòng kết nối lại.";
            await MarkSepayVerificationErrorAsync(account, missingMsg, syncTenantFlag: true, ct);
            throw new BusinessException("SEPAY_TOKEN_REQUIRED", missingMsg);
        }

        await VerifyWithSepayOrThrowAsync(account, storedToken, syncTenantFlag: true, isResume: false, ct);

        account.SepayConnectionStatus = SepayConnectionStatus.Connected;
        account.SepayLastVerifiedAtUtc = DateTime.UtcNow;
        account.SepayLastError = null;
        account.UpdatedAt = DateTime.UtcNow;
        tenant.IsSepayEnabled = true;
        await _unitOfWork.SaveChangesAsync(ct);

        return new SepayConnectionDto(
            SepayConnectionStatus.Connected.ToString(),
            account.SepayLastVerifiedAtUtc,
            null,
            null,
            tenant.SepayWebhookSecret);
    }

    private async Task<FinanceAccount> RequireBankAccountAsync(Guid id, CancellationToken ct)
    {
        var account = await _repo.GetByIdAsync(id, ct);
        if (account == null || account.AccountType != FinanceAccountType.Bank)
            throw new NotFoundException("Không tìm thấy tài khoản ngân hàng.");
        return account;
    }

    private async Task VerifyWithSepayOrThrowAsync(
        FinanceAccount account,
        string apiToken,
        bool syncTenantFlag,
        bool isResume,
        CancellationToken ct)
    {
        try
        {
            await _sepayGateway.VerifyBankAccountAsync(apiToken, account.AccountNumber ?? string.Empty, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            var friendlyReason = ResolveFriendlySepayError(ex);
            await MarkSepayVerificationErrorAsync(account, friendlyReason, syncTenantFlag, ct);
            var prefix = isResume ? "Không thể bật lại SePay" : "Không thể xác minh kết nối SePay";
            throw new BusinessException("SEPAY_VERIFICATION_FAILED", $"{prefix}: {friendlyReason}");
        }
    }

    private static string ResolveFriendlySepayError(Exception ex)
    {
        if (ex is TaskCanceledException)
            return "Kết nối tới SePay quá thời gian chờ. Vui lòng thử lại sau.";

        if (ex is HttpRequestException or JsonException)
            return "Không thể kết nối hoặc đọc phản hồi từ hệ thống SePay lúc này.";

        // Chỉ giữ lại thông báo tiếng Việt có kiểm soát từ SepayGatewayAdapter
        if (ex.Message.Contains("liên kết", StringComparison.OrdinalIgnoreCase))
            return "Số tài khoản chưa được liên kết trong tài khoản SePay này.";

        return "Mã kết nối không hợp lệ hoặc kết nối SePay đang bị gián đoạn.";
    }

    private async Task MarkSepayVerificationErrorAsync(
        FinanceAccount account,
        string friendlyMessage,
        bool syncTenantFlag,
        CancellationToken ct)
    {
        account.SepayConnectionStatus = SepayConnectionStatus.Error;
        account.SepayLastError = friendlyMessage.Length > 500 ? friendlyMessage[..500] : friendlyMessage;
        account.UpdatedAt = DateTime.UtcNow;

        if (syncTenantFlag)
            await SyncTenantSepayFlagIfNoOtherConnectedAsync(account.TenantId, account.Id, ct);

        await _unitOfWork.SaveChangesAsync(ct);
    }

    private async Task SyncTenantSepayFlagIfNoOtherConnectedAsync(
        string tenantId,
        Guid excludeAccountId,
        CancellationToken ct)
    {
        if (await _repo.HasOtherConnectedSepayBankAsync(tenantId, excludeAccountId, ct)) return;

        var tenant = await _repo.GetTenantByIdAsync(tenantId, ct);
        if (tenant != null) tenant.IsSepayEnabled = false;
    }
}
