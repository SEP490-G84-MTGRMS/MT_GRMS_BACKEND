using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Finance.FinanceAccounts;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Infrastructure.Services;

/// <summary>
/// Phần tích hợp SePay cho FinanceAccountService: kết nối token, ngắt kết nối (Paused), bật lại và kiểm tra kết nối.
/// </summary>
public partial class FinanceAccountService
{
    public async Task<FinanceAccountOpResult<SepayConnectionDto>> ConnectSepayAsync(
        Guid id,
        ConnectSepayRequest request,
        string fallbackWebhookUrl,
        CancellationToken ct = default)
    {
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null || account.AccountType != FinanceAccountType.Bank)
            return FinanceAccountOpResult<SepayConnectionDto>.NotFound("BANK_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản ngân hàng.");

        if (string.IsNullOrWhiteSpace(request.ApiToken))
            return FinanceAccountOpResult<SepayConnectionDto>.BadRequest("SEPAY_TOKEN_REQUIRED", "API Token SePay là bắt buộc.");

        try
        {
            var trimmedToken = request.ApiToken.Trim();
            await _sepayGateway.VerifyBankAccountAsync(trimmedToken, account.AccountNumber ?? string.Empty, ct);

            var tenant = await _db.Tenants.FirstOrDefaultAsync(x => x.Id == account.TenantId && !x.IsDeleted, ct);
            if (tenant == null)
                return FinanceAccountOpResult<SepayConnectionDto>.NotFound("TENANT_NOT_FOUND", "Không tìm thấy cửa hàng.");

            tenant.SepayApiKeyEncrypted = _sepayGateway.ProtectApiToken(trimmedToken);
            tenant.SepayWebhookSecret = string.IsNullOrWhiteSpace(tenant.SepayWebhookSecret)
                ? Convert.ToHexString(Guid.NewGuid().ToByteArray())
                : tenant.SepayWebhookSecret;
            tenant.IsSepayEnabled = true;

            account.SepayConnectionStatus = "Connected";
            account.SepayLastVerifiedAtUtc = DateTime.UtcNow;
            account.SepayLastError = null;
            account.IsDefaultForVietQr = true;
            account.IsActive = true;
            account.UpdatedAt = DateTime.UtcNow;

            if (account.BranchId.HasValue)
            {
                await DeactivateOtherBankAccountsAsync(account.Id, account.BranchId.Value, ct);
                var branch = await _db.Branches.FirstOrDefaultAsync(x => x.Id == account.BranchId.Value, ct);
                if (branch != null) branch.CurrentBankFinanceAccountId = account.Id;
            }
            else
            {
                await EnsureSingleBankDefaultAsync(account, ct);
            }

            await _db.SaveChangesAsync(ct);
            var webhookUrl = _sepayGateway.ResolvePublicWebhookUrl(fallbackWebhookUrl);
            var dto = new SepayConnectionDto("Connected", account.SepayLastVerifiedAtUtc, null, webhookUrl, tenant.SepayWebhookSecret);
            return FinanceAccountOpResult<SepayConnectionDto>.Ok(dto, "Kết nối SePay thành công.");
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            var errorMessage = await MarkSepayVerificationErrorAsync(account, ex.Message, syncTenantFlag: false, ct);
            return FinanceAccountOpResult<SepayConnectionDto>.BadRequest(
                "SEPAY_VERIFICATION_FAILED",
                $"Không thể xác minh SePay: {errorMessage}");
        }
    }

    public async Task<FinanceAccountOpResult<bool>> DisconnectSepayAsync(Guid id, CancellationToken ct = default)
    {
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null || account.AccountType != FinanceAccountType.Bank)
            return FinanceAccountOpResult<bool>.NotFound("BANK_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản ngân hàng.");

        var wasConfigured = string.Equals(account.SepayConnectionStatus, "Connected", StringComparison.OrdinalIgnoreCase)
            || string.Equals(account.SepayConnectionStatus, "Paused", StringComparison.OrdinalIgnoreCase)
            || account.SepayLastVerifiedAtUtc.HasValue;

        // Giữ lại cấu hình SePay đã xác minh (Paused) để bật lại bằng 1 click
        account.SepayConnectionStatus = wasConfigured ? "Paused" : "NotConfigured";
        account.SepayLastError = null;
        await SyncTenantSepayFlagIfNoOtherConnectedAsync(account.TenantId, account.Id, ct);

        if (!account.IsActive)
        {
            var branch = await _db.Branches.FirstOrDefaultAsync(x => x.CurrentBankFinanceAccountId == account.Id, ct);
            if (branch != null) branch.CurrentBankFinanceAccountId = null;
        }

        account.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return FinanceAccountOpResult<bool>.Ok(
            true,
            "Đã chuyển sang VietQR thủ công. Cấu hình SePay vẫn được lưu để bật lại bất cứ lúc nào.");
    }

    public async Task<FinanceAccountOpResult<bool>> ResumeSepayAsync(Guid id, CancellationToken ct = default)
    {
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null || account.AccountType != FinanceAccountType.Bank)
            return FinanceAccountOpResult<bool>.NotFound("BANK_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản ngân hàng.");

        var tenant = await _db.Tenants.FirstOrDefaultAsync(x => x.Id == account.TenantId && !x.IsDeleted, ct);
        if (tenant == null)
            return FinanceAccountOpResult<bool>.NotFound("TENANT_NOT_FOUND", "Không tìm thấy cửa hàng.");

        if (string.IsNullOrWhiteSpace(tenant.SepayApiKeyEncrypted) ||
            (!string.Equals(account.SepayConnectionStatus, "Paused", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(account.SepayConnectionStatus, "Connected", StringComparison.OrdinalIgnoreCase)))
        {
            return FinanceAccountOpResult<bool>.BadRequest(
                "SEPAY_TOKEN_REQUIRED",
                "Tài khoản chưa có cấu hình SePay được lưu. Vui lòng kết nối lại bằng API Token SePay.");
        }

        var storedToken = _sepayGateway.UnprotectApiToken(tenant.SepayApiKeyEncrypted);
        if (string.IsNullOrWhiteSpace(storedToken))
        {
            return FinanceAccountOpResult<bool>.BadRequest(
                "SEPAY_TOKEN_REQUIRED",
                "Không thể đọc API Token SePay đã lưu. Vui lòng nhập lại API Token để kết nối.");
        }

        try
        {
            await _sepayGateway.VerifyBankAccountAsync(storedToken, account.AccountNumber ?? string.Empty, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            var errorMessage = await MarkSepayVerificationErrorAsync(account, ex.Message, syncTenantFlag: true, ct);
            return FinanceAccountOpResult<bool>.BadRequest(
                "SEPAY_VERIFICATION_FAILED",
                $"Không thể bật lại SePay do xác minh thất bại: {errorMessage}");
        }

        await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
        tenant.IsSepayEnabled = true;
        tenant.UpdatedAt = DateTime.UtcNow;
        account.SepayConnectionStatus = "Connected";
        account.SepayLastVerifiedAtUtc = DateTime.UtcNow;
        account.SepayLastError = null;
        account.IsActive = true;
        account.IsDefaultForVietQr = true;
        account.UpdatedAt = DateTime.UtcNow;

        if (account.BranchId.HasValue)
        {
            await DeactivateOtherBankAccountsAsync(account.Id, account.BranchId.Value, ct);
            var branch = await _db.Branches.FirstOrDefaultAsync(x => x.Id == account.BranchId.Value && !x.IsDeleted, ct);
            if (branch != null) branch.CurrentBankFinanceAccountId = account.Id;
        }

        await _db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);

        return FinanceAccountOpResult<bool>.Ok(true, "Đã xác minh và bật lại chế độ SePay tự động bằng cấu hình đã lưu.");
    }

    public async Task<FinanceAccountOpResult<SepayConnectionDto>> VerifySepayAsync(Guid id, CancellationToken ct = default)
    {
        var account = await _db.FinanceAccounts.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (account == null || account.AccountType != FinanceAccountType.Bank)
            return FinanceAccountOpResult<SepayConnectionDto>.NotFound("BANK_ACCOUNT_NOT_FOUND", "Không tìm thấy tài khoản ngân hàng.");

        var tenant = await _db.Tenants.FirstOrDefaultAsync(x => x.Id == account.TenantId && !x.IsDeleted, ct);
        if (tenant == null)
            return FinanceAccountOpResult<SepayConnectionDto>.NotFound("TENANT_NOT_FOUND", "Không tìm thấy cửa hàng.");

        var storedToken = _sepayGateway.UnprotectApiToken(tenant.SepayApiKeyEncrypted);
        if (string.IsNullOrWhiteSpace(storedToken))
        {
            var errorMessage = await MarkSepayVerificationErrorAsync(
                account,
                "Chưa có API Token SePay hợp lệ được lưu. Vui lòng kết nối lại bằng API Token.",
                syncTenantFlag: true,
                ct);
            return FinanceAccountOpResult<SepayConnectionDto>.BadRequest("SEPAY_TOKEN_REQUIRED", errorMessage);
        }

        try
        {
            await _sepayGateway.VerifyBankAccountAsync(storedToken, account.AccountNumber ?? string.Empty, ct);
            account.SepayConnectionStatus = "Connected";
            account.SepayLastVerifiedAtUtc = DateTime.UtcNow;
            account.SepayLastError = null;
            account.UpdatedAt = DateTime.UtcNow;
            tenant.IsSepayEnabled = true;
            await _db.SaveChangesAsync(ct);

            var dto = new SepayConnectionDto("Connected", account.SepayLastVerifiedAtUtc, null, null, tenant.SepayWebhookSecret);
            return FinanceAccountOpResult<SepayConnectionDto>.Ok(dto, "Kết nối SePay đang hoạt động bình thường.");
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            var errorMessage = await MarkSepayVerificationErrorAsync(account, ex.Message, syncTenantFlag: true, ct);
            return FinanceAccountOpResult<SepayConnectionDto>.BadRequest(
                "SEPAY_VERIFICATION_FAILED",
                $"Kết nối SePay đang bị gián đoạn: {errorMessage}");
        }
    }

    private async Task<string> MarkSepayVerificationErrorAsync(
        FinanceAccount account,
        string rawErrorMessage,
        bool syncTenantFlag,
        CancellationToken ct)
    {
        account.SepayConnectionStatus = "Error";
        account.SepayLastError = rawErrorMessage.Length > 500 ? rawErrorMessage[..500] : rawErrorMessage;
        account.UpdatedAt = DateTime.UtcNow;

        if (syncTenantFlag)
            await SyncTenantSepayFlagIfNoOtherConnectedAsync(account.TenantId, account.Id, ct);

        await _db.SaveChangesAsync(ct);
        return account.SepayLastError;
    }

    private async Task SyncTenantSepayFlagIfNoOtherConnectedAsync(
        string tenantId,
        Guid excludeAccountId,
        CancellationToken ct)
    {
        var hasOtherSepayBank = await _db.FinanceAccounts.AnyAsync(
            x => x.Id != excludeAccountId && !x.IsDeleted &&
                 x.AccountType == FinanceAccountType.Bank &&
                 x.SepayConnectionStatus == "Connected",
            ct);

        if (!hasOtherSepayBank)
        {
            var tenant = await _db.Tenants.FirstOrDefaultAsync(x => x.Id == tenantId && !x.IsDeleted, ct);
            if (tenant != null) tenant.IsSepayEnabled = false;
        }
    }
}
