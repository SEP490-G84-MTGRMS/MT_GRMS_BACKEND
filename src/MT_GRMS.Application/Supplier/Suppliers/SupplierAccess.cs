using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Suppliers;

internal static class SupplierAccess
{
    /// <summary>Chuẩn hóa tên role và kiểm tra người dùng có phải Store Owner hoặc Admin.</summary>
    public static bool IsStoreOwner(ITenantContext tenantContext)
    {
        // Chuẩn hóa StoreOwner / STORE_OWNER / store-owner → STOREOWNER
        var role = (tenantContext.CurrentRole ?? string.Empty)
            .Trim()
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();
        return role is "STOREOWNER" or "ADMIN";
    }

    /// <summary>Chặn thao tác ghi nếu người dùng không phải Store Owner/Admin.</summary>
    public static void EnsureStoreOwner(ITenantContext tenantContext)
    {
        if (!IsStoreOwner(tenantContext))
        {
            throw new BusinessException("FORBIDDEN", "Chỉ Store Owner được thay đổi thông tin nhà cung cấp.");
        }
    }

    /// <summary>Owner/Admin được xem; các role khác cần có chi nhánh trong ngữ cảnh đăng nhập theo quy tắc hiện tại.</summary>
    public static bool CanViewSupplier(ITenantContext tenantContext, Supplier supplier)
    {
        if (IsStoreOwner(tenantContext))
        {
            return true;
        }

        return tenantContext.CurrentBranchId is Guid branchId && branchId != Guid.Empty
            && supplier.BranchId == branchId;
    }
}
