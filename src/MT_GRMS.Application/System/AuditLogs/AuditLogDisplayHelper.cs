using System.Text.Json.Nodes;
using MT_GRMS.Application.Common.Interfaces;

namespace MT_GRMS.Application.AuditLogs;

public static class AuditLogDisplayHelper
{
    public static readonly IReadOnlyDictionary<string, string> ModuleLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [AuditModules.Auth] = "Đăng nhập & Tài khoản",
        [AuditModules.Order] = "Bán hàng & Hóa đơn",
        [AuditModules.Shift] = "Ca bán hàng",
        [AuditModules.GoodsReceipt] = "Nhập hàng",
        [AuditModules.Stocktake] = "Kiểm kê kho",
        [AuditModules.Transfer] = "Điều chuyển kho",
        [AuditModules.Cashbook] = "Sổ quỹ",
        [AuditModules.Product] = "Hàng hóa",
        [AuditModules.Employee] = "Nhân viên",
        [AuditModules.Branch] = "Chi nhánh",
        [AuditModules.Subscription] = "Gói dịch vụ",
        [AuditModules.Tenant] = "Cửa hàng",
        [AuditModules.Plan] = "Gói cước SaaS",
        [AuditModules.System] = "Hệ thống",
    };

    public static readonly IReadOnlyDictionary<string, string> ActionLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["AUTH_LOGIN"] = "Đăng nhập",
        ["AUTH_LOGOUT"] = "Đăng xuất",
        ["AUTH_PROFILE_UPDATED"] = "Cập nhật hồ sơ",
        ["AUTH_PASSWORD_CHANGED"] = "Đổi mật khẩu",
        ["ORDER_CREATED"] = "Tạo hóa đơn",
        ["ORDER_PAYMENT_CONFIRMED"] = "Xác nhận thanh toán",
        ["ORDER_CANCELLED"] = "Hủy hóa đơn",
        ["ORDER_RETURN_EXCHANGE"] = "Đổi / Trả hàng",
        ["SHIFT_OPENED"] = "Mở ca bán hàng",
        ["SHIFT_CLOSED"] = "Chốt ca bán hàng",
        ["SHIFT_HANDOVER_CONFIRMED"] = "Xác nhận bàn giao ca",
        ["SHIFT_CASH_MOVEMENT_CREATED"] = "Thu / Chi két quầy",
        ["SHIFT_CASH_MOVEMENT_APPROVED"] = "Duyệt phiếu chi két",
        ["GOODS_RECEIPT_CREATED"] = "Tạo nháp phiếu nhập",
        ["GOODS_RECEIPT_UPDATED"] = "Sửa nháp phiếu nhập",
        ["GOODS_RECEIPT_COMPLETED"] = "Hoàn tất nhập hàng",
        ["GOODS_RECEIPT_CANCELLED"] = "Hủy phiếu nhập hàng",
        ["GOODS_RECEIPT_DELETED"] = "Xóa nháp phiếu nhập",
        ["GOODS_RECEIPT_QUICK_STOCK_IN"] = "Nhập nhanh tại POS",
        ["GOODS_RECEIPT_RETURN_CREATED"] = "Trả hàng nhà cung cấp",
        ["STOCKTAKE_CREATED"] = "Tạo nháp kiểm kê",
        ["STOCKTAKE_UPDATED"] = "Cập nhật kiểm kê",
        ["STOCKTAKE_COMPLETED"] = "Cân bằng kiểm kê",
        ["TRANSFER_CREATED"] = "Tạo phiếu chuyển kho",
        ["TRANSFER_DISPATCHED"] = "Xuất chuyển kho",
        ["TRANSFER_RECEIVED"] = "Nhận hàng chuyển kho",
        ["TRANSFER_CANCELLED"] = "Hủy phiếu chuyển kho",
        ["TRANSFER_RETURNED"] = "Hoàn kho chuyển hàng",
        ["CASHBOOK_RECEIPT_CREATED"] = "Lập phiếu thu",
        ["CASHBOOK_PAYMENT_CREATED"] = "Lập phiếu chi",
        ["CASHBOOK_ENTRY_VOIDED"] = "Hủy bút toán sổ quỹ",
        ["CASHBOOK_FUND_TRANSFERRED"] = "Chuyển quỹ nội bộ",
        ["PRODUCT_CREATED"] = "Thêm hàng hóa",
        ["PRODUCT_INITIAL_IMPORT"] = "Nhập Excel tồn kho ban đầu",
        ["PRODUCT_QUICK_CREATED"] = "Thêm nhanh hàng hóa POS",
        ["PRODUCT_UPDATED"] = "Cập nhật hàng hóa",
        ["PRODUCT_DELETED"] = "Xóa hàng hóa",
        ["PRODUCT_STATUS_UPDATED"] = "Đổi trạng thái hàng hóa",
        ["BRANCH_PRODUCT_UPDATED"] = "Sửa giá bán chi nhánh",
        ["BRANCH_PRODUCT_STATUS_TOGGLED"] = "Đổi trạng thái SP chi nhánh",
        ["EMPLOYEE_CREATED"] = "Thêm nhân viên",
        ["EMPLOYEE_UPDATED"] = "Cập nhật nhân viên",
        ["EMPLOYEE_STATUS_UPDATED"] = "Đổi trạng thái nhân viên",
        ["EMPLOYEE_ACCOUNT_CREATED"] = "Cấp tài khoản nhân viên",
        ["BRANCH_CREATED"] = "Thêm chi nhánh",
        ["BRANCH_UPDATED"] = "Cập nhật chi nhánh",
        ["BRANCH_STATUS_TOGGLED"] = "Đổi trạng thái chi nhánh",
        ["BRANCH_DELETED"] = "Xóa chi nhánh",
        ["BRANCH_ADDON_PURCHASED"] = "Mua thêm chi nhánh",
        ["TENANT_CREATED"] = "Tạo cửa hàng mới",
        ["TENANT_REGISTERED"] = "Đăng ký cửa hàng",
        ["TRIAL_ACTIVATED"] = "Kích hoạt dùng thử",
        ["TENANT_UPDATED"] = "Cập nhật cửa hàng",
        ["TENANT_LOCKED"] = "Khóa gian hàng",
        ["TENANT_UNLOCKED"] = "Mở khóa gian hàng",
        ["TENANT_GRACE_EXTENDED"] = "Gia hạn ân hạn",
        ["PLAN_CREATED"] = "Tạo gói dịch vụ",
        ["PLAN_UPDATED"] = "Cập nhật gói dịch vụ",
        ["PLAN_STATUS_TOGGLED"] = "Đổi trạng thái gói dịch vụ",
        ["PLAN_DELETED"] = "Xóa gói dịch vụ",
    };

    public static string GetModuleLabel(string? module)
        => !string.IsNullOrWhiteSpace(module) && ModuleLabels.TryGetValue(module, out var label)
            ? label
            : (string.IsNullOrWhiteSpace(module) ? "Hệ thống" : module);

    public static string GetActionLabel(string? actionType)
        => !string.IsNullOrWhiteSpace(actionType) && ActionLabels.TryGetValue(actionType, out var label)
            ? label
            : (string.IsNullOrWhiteSpace(actionType) ? "Thao tác" : actionType);

    public static string GetRoleLabel(string? role) => (role ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "ADMIN" => "Quản trị nền tảng",
        "STORE_OWNER" or "STOREOWNER" => "Chủ cửa hàng",
        "STAFF" or "EMPLOYEE" or "CASHIER" => "Nhân viên",
        _ => string.IsNullOrWhiteSpace(role) ? "—" : role
    };

    public static (DateTime StartUtc, DateTime EndUtc)? ResolveDateRangeUtc(string dateRange)
    {
        if (string.IsNullOrWhiteSpace(dateRange) || string.Equals(dateRange, "all", StringComparison.OrdinalIgnoreCase))
            return null;

        var now = DateTime.UtcNow;
        var localToday = now.AddHours(7).Date;
        var days = dateRange switch
        {
            "7d" => 6,
            "30d" => 29,
            _ => 0
        };
        var start = localToday.AddDays(-days).AddHours(-7);
        return (start, now);
    }

    public static JsonNode? SanitizeJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var node = JsonNode.Parse(json);
            Redact(node);
            return node;
        }
        catch (System.Text.Json.JsonException)
        {
            return JsonValue.Create("Dữ liệu lịch sử không đúng định dạng JSON.");
        }
    }

    private static void Redact(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(x => x.Key).ToArray())
            {
                var name = key.ToLowerInvariant();
                if (new[] { "password", "token", "secret", "otp", "cookie", "authorization" }.Any(name.Contains))
                    obj[key] = "[Đã ẩn]";
                else
                    Redact(obj[key]);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array) Redact(child);
        }
    }
}
