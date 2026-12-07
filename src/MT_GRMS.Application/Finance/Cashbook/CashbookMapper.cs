using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Finance.Payments;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using Riok.Mapperly.Abstractions;

namespace MT_GRMS.Application.Cashbook;

/// <summary>
/// Mapper sinh code lúc biên dịch bằng Riok.Mapperly (không reflection, kiểm tra lệch field ngay khi build)
/// dùng để chuyển đổi giữa thực thể DB (CashbookEntry, FinanceAccount) và Response DTO của phân hệ Sổ quỹ.
/// </summary>
[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Target)]
internal static partial class CashbookMapper
{
    /// <summary>
    /// Ánh xạ 1 dòng CashbookEntry sang CashbookEntryResponse.
    /// Không suy đoán mù CategoryName hay hardcode tên quỹ/người lập khi thiếu dữ liệu.
    /// </summary>
    public static CashbookEntryResponse ToEntryResponse(
        CashbookEntry entry,
        FinanceAccount? account = null,
        string? createdByName = null,
        bool isVoided = false)
    {
        var resolvedAccount = account ?? entry.Account;
        var accountType = resolvedAccount?.AccountType.ToString() ?? string.Empty;
        var accountName = resolvedAccount != null ? FormatAccountDisplayName(resolvedAccount) : null;
        var category = !string.IsNullOrWhiteSpace(entry.CategoryName)
            ? entry.CategoryName.Trim()
            : entry.CategoryCode;
        var creator = string.IsNullOrWhiteSpace(createdByName) ? null : createdByName.Trim();

        return MapEntryCore(entry, accountType, accountName, category, creator, isVoided);
    }

    /// <summary>
    /// Ánh xạ 1 tài khoản quỹ FinanceAccount sang CashAccountResponse (ghép sẵn BranchName).
    /// </summary>
    public static CashAccountResponse ToAccountResponse(
        FinanceAccount account,
        IReadOnlyDictionary<Guid, string> branchMap)
    {
        var branchName = account.BranchId.HasValue && branchMap.TryGetValue(account.BranchId.Value, out var name)
            ? name
            : (account.AccountType == FinanceAccountType.Bank ? "Toàn hệ thống" : "Chi nhánh chính");

        var isBank = account.AccountType == FinanceAccountType.Bank;
        var displayName = FormatAccountDisplayName(account);
        var apiAccountType = isBank ? "BANK" : "CASH";
        var isSafeDeposit = account.AccountType == FinanceAccountType.Safe;

        var sepayConnectionStatus = isBank ? account.SepayConnectionStatus.ToString() : null;
        var tenantPrefix = isBank && !string.IsNullOrWhiteSpace(account.TenantId)
            ? PosPaymentService.GetTenantPrefix(account.TenantId)
            : null;

        return MapAccountCore(
            account,
            branchName,
            displayName,
            apiAccountType,
            isBank ? account.BankName : null,
            isBank ? account.AccountNumber : null,
            isSafeDeposit,
            isBank ? account.BankCode : null,
            isBank ? account.AccountHolderName : null,
            isBank && account.IsDefaultForVietQr,
            sepayConnectionStatus,
            tenantPrefix);
    }

    /// <summary>
    /// Chuẩn hóa tên hiển thị của tài khoản quỹ (dùng chung cho cả /accounts và /entries để khớp 100%).
    /// </summary>
    public static string FormatAccountDisplayName(FinanceAccount account)
    {
        if (account.AccountType == FinanceAccountType.Bank)
        {
            if (!string.IsNullOrWhiteSpace(account.BankName) && !string.IsNullOrWhiteSpace(account.AccountNumber))
                return $"{account.BankName} - TK {account.AccountNumber}";
            if (!string.IsNullOrWhiteSpace(account.AccountName))
                return account.AccountName;
            return account.BankName ?? string.Empty;
        }

        return account.AccountName?.Trim() ?? string.Empty;
    }

    [MapProperty(nameof(CashbookEntry.EntryType), nameof(CashbookEntryResponse.EntryType), Use = nameof(FormatEntryType))]
    [MapProperty(nameof(CashbookEntry.CounterpartyType), nameof(CashbookEntryResponse.CounterpartyType), Use = nameof(FormatCounterpartyType))]
    private static partial CashbookEntryResponse MapEntryCore(
        CashbookEntry entry,
        string accountType,
        string? accountName,
        string? category,
        string? createdByName,
        bool isVoided);

    private static partial CashAccountResponse MapAccountCore(
        FinanceAccount account,
        string branchName,
        string accountName,
        string accountType,
        string? bankName,
        string? accountNumber,
        bool isSafeDeposit,
        string? bankCode,
        string? accountHolderName,
        bool isDefaultForVietQr,
        string? sepayConnectionStatus,
        string? tenantPrefix);

    private static string FormatEntryType(CashbookEntryType entryType) => entryType.ToString();

    private static string? FormatCounterpartyType(CounterpartyType? counterpartyType) =>
        counterpartyType?.ToString();
}
