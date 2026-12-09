using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using Riok.Mapperly.Abstractions;

namespace MT_GRMS.Application.Finance.FinanceAccounts;

/// <summary>
/// Mapper sinh code compile-time bằng Riok.Mapperly chuyển đổi FinanceAccount sang FinanceAccountDto.
/// Tập trung toàn bộ quy tắc tính toán cờ quyền thao tác (CanRename, CanEditIdentity, CanDelete, CanToggleStatus) tại 1 nguồn duy nhất.
/// </summary>
[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Target)]
internal static partial class FinanceAccountMapper
{
    public static FinanceAccountDto ToDto(
        FinanceAccount account,
        IReadOnlyDictionary<Guid, string> branchNames,
        bool hasTransactions,
        int activeSameTypeCountInBranch = 1)
    {
        var branchName = ResolveBranchName(account.BranchId, branchNames);
        var scope = account.BranchId.HasValue ? "Branch" : "Shared";
        var maskedAccountNumber = FinanceAccountFormatters.MaskAccountNumber(account.AccountNumber);

        var isProtectedSingleFund =
            account.IsActive &&
            (account.AccountType == FinanceAccountType.Safe ||
             (account.AccountType == FinanceAccountType.Till && activeSameTypeCountInBranch <= 1));

        var canDelete = !hasTransactions && !isProtectedSingleFund;
        var (canToggleStatus, blockedReason) = ResolveToggleCapability(account, activeSameTypeCountInBranch);

        return MapCore(
            account,
            branchName,
            maskedAccountNumber,
            hasTransactions,
            canEditIdentity: !hasTransactions,
            canDelete,
            scope,
            canRename: true,
            canToggleStatus,
            blockedReason);
    }

    private static (bool CanToggle, string? Reason) ResolveToggleCapability(
        FinanceAccount account,
        int activeSameTypeCountInBranch)
    {
        if (account.AccountType == FinanceAccountType.Safe && account.IsActive)
        {
            return (false, "Két sắt của chi nhánh luôn duy trì hoạt động để phục vụ sổ quỹ.");
        }

        if (account.AccountType == FinanceAccountType.Till && account.IsActive)
        {
            if (activeSameTypeCountInBranch <= 1)
            {
                return (false, "Chi nhánh phải duy trì ít nhất 01 Két quầy đang hoạt động để phục vụ bán hàng.");
            }

            if (account.CurrentBalance != 0m)
            {
                return (false, "Cần chuyển hết số dư của két quầy này trên Sổ quỹ về 0 đ trước khi tạm ngưng.");
            }

            return (true, null);
        }

        if (account.AccountType == FinanceAccountType.Bank && account.IsActive && account.CurrentBalance != 0m)
        {
            return (false, "Cần chuyển hết số dư của tài khoản này trên Sổ quỹ về 0 đ trước khi tạm ngưng.");
        }

        return (true, null);
    }

    private static string ResolveBranchName(Guid? branchId, IReadOnlyDictionary<Guid, string> branchNames)
    {
        if (!branchId.HasValue) return "Toàn cửa hàng";
        return branchNames.TryGetValue(branchId.Value, out var name) ? name : "Toàn cửa hàng";
    }

    [MapProperty(nameof(FinanceAccount.AccountType), nameof(FinanceAccountDto.AccountType), Use = nameof(FormatAccountType))]
    [MapProperty(nameof(FinanceAccount.SepayConnectionStatus), nameof(FinanceAccountDto.SepayConnectionStatus), Use = nameof(FormatSepayStatus))]
    private static partial FinanceAccountDto MapCore(
        FinanceAccount account,
        string branchName,
        string? maskedAccountNumber,
        bool hasTransactions,
        bool canEditIdentity,
        bool canDelete,
        string scope,
        bool canRename,
        bool canToggleStatus,
        string? toggleStatusBlockedReason);

    private static string FormatAccountType(FinanceAccountType value) => value.ToString();

    private static string FormatSepayStatus(SepayConnectionStatus value) => value.ToString();
}

/// <summary>
/// Pure formatting helpers kept outside the [Mapper] class so Riok.Mapperly never auto-registers
/// a string -> string helper as an implicit property mapper.
/// </summary>
internal static class FinanceAccountFormatters
{
    public static string? MaskAccountNumber(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Length <= 4) return value;
        return $"**** {value[^4..]}";
    }
}
