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
    /// <summary>Chuyển FinanceAccount sang FinanceAccountDto kèm cờ quyền thao tác (CanDelete, CanEditIdentity, CanToggleStatus).</summary>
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

    /// <summary>Xác định tài khoản/két có được phép bật/tắt trạng thái hay không kèm lý do chặn (Két sắt, Két quầy cuối, hoặc số dư != 0đ).</summary>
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

    /// <summary>Tra cứu tên chi nhánh hiển thị theo BranchId (null = "Toàn cửa hàng").</summary>
    private static string ResolveBranchName(Guid? branchId, IReadOnlyDictionary<Guid, string> branchNames)
    {
        if (!branchId.HasValue) return "Toàn cửa hàng";
        return branchNames.TryGetValue(branchId.Value, out var name) ? name : "Toàn cửa hàng";
    }

    /// <summary>Hàm sinh tự động bởi Riok.Mapperly để gán toàn bộ trường DTO từ entity và các cờ đã tính.</summary>
    [MapProperty(nameof(FinanceAccount.AccountType), nameof(FinanceAccountDto.AccountType), Use = nameof(FormatAccountType))]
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

    /// <summary>Định dạng enum FinanceAccountType sang chuỗi tên chuẩn ("Till", "Safe", "Bank").</summary>
    private static string FormatAccountType(FinanceAccountType value) => value.ToString();
}

/// <summary>
/// Pure formatting helpers kept outside the [Mapper] class so Riok.Mapperly never auto-registers
/// a string -> string helper as an implicit property mapper.
/// </summary>
internal static class FinanceAccountFormatters
{
    /// <summary>Che số tài khoản ngân hàng dạng "**** 1234" (chỉ giữ 4 ký tự cuối để bảo mật khi hiển thị).</summary>
    public static string? MaskAccountNumber(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Length <= 4) return value;
        return $"**** {value[^4..]}";
    }
}
