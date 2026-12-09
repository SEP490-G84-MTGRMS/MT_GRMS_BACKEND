namespace MT_GRMS.Domain.Enums;

/// <summary>
/// Flat lifecycle states for inter-branch inventory transfers (FE-15):
/// - Pending: Created by Store Owner and waiting for source branch dispatch.
/// - InTransit: Source branch stock deducted under FOR UPDATE; goods are in transit.
/// - Completed: Destination branch received goods (with or without discrepancy) and updated WAC.
/// - Cancelled: Cancelled before dispatch (from Pending); no stock mutation occurred.
/// - Returned: Returned to source branch while InTransit; source branch stock restored.
/// </summary>
public enum TransferStatus
{
    Pending = 1,
    InTransit = 2,
    Completed = 3,
    Cancelled = 4,
    Returned = 5
}

/// <summary>
/// Trạng thái vòng đời của phiếu kiểm kê (Stocktakes):
/// - Draft ("DRAFT"): Bản nháp đang kiểm đếm hoặc phiếu hàng lỗi đổi/trả đang chờ Chủ cửa hàng xác nhận.
/// - Completed ("COMPLETED"): Đã hoàn thành / xác nhận đối soát.
/// </summary>
public enum StocktakeStatus
{
    Draft = 0,
    Completed = 1
}

/// <summary>Hàm chuyển đổi 2 chiều giữa enum StocktakeStatus và chuỗi chuẩn API/DB ("DRAFT" / "COMPLETED").</summary>
public static class StocktakeStatusExtensions
{
    public static string ToApiString(this StocktakeStatus status) => status switch
    {
        StocktakeStatus.Completed => "COMPLETED",
        _ => "DRAFT"
    };

    public static bool TryParseApiStatus(string? value, out StocktakeStatus status)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            status = StocktakeStatus.Draft;
            return false;
        }

        switch (value.Trim().ToUpperInvariant())
        {
            case "DRAFT":
            case "0":
                status = StocktakeStatus.Draft;
                return true;
            case "COMPLETED":
            case "APPROVED":
            case "1":
                status = StocktakeStatus.Completed;
                return true;
            default:
                status = StocktakeStatus.Draft;
                return false;
        }
    }

    public static StocktakeStatus ParseOrDefault(string? value) =>
        TryParseApiStatus(value, out var parsed) ? parsed : StocktakeStatus.Draft;
}

/// <summary>
/// Phân loại mục đích / lý do lập phiếu kiểm kê (Stocktakes.ReasonType), lưu DB dạng chuỗi chuẩn API:
/// - Periodic ("PERIODIC"): Kiểm kê định kỳ hàng ngày/tuần/tháng; chênh lệch âm hạch toán vào "Hao hụt kiểm kho &amp; điều chuyển" (mục 6 P&amp;L).
/// - Anomaly ("ANOMALY"): Kiểm kê đột xuất khi phát hiện đổ vỡ, hết hạn, thất thoát; chênh lệch âm hạch toán vào "Hao hụt kiểm kho &amp; điều chuyển" (mục 6 P&amp;L).
/// - OwnerRequest ("OWNER_REQUEST"): Kiểm kê theo yêu cầu của Chủ cửa hàng; chênh lệch âm hạch toán vào "Hao hụt kiểm kho &amp; điều chuyển" (mục 6 P&amp;L).
/// - InternalUse ("INTERNAL_USE"): Xuất dùng nội bộ cho cửa hàng; chênh lệch âm hạch toán vào "Xuất dùng nội bộ" trong Chi phí vận hành (mục 6 P&amp;L).
/// - OffPosSale ("OFF_POS_SALE"): Cân bằng tồn kho cho hàng bán ngoài POS (đi kèm phiếu thu OFF_POS_SALE ở Sổ quỹ); chênh lệch âm hạch toán vào Giá vốn hàng bán COGS (mục 4 P&amp;L).
/// - CustomerReturn ("CUSTOMER_RETURN"): Phiếu hàng lỗi đổi/trả phát sinh tự động từ POS; không cộng lại tồn bán, chỉ chờ Chủ cửa hàng xác nhận.
/// </summary>
public enum StocktakeReasonType
{
    Periodic = 0,
    Anomaly = 1,
    OwnerRequest = 2,
    InternalUse = 3,
    OffPosSale = 4,
    CustomerReturn = 5
}

/// <summary>Hàm chuyển đổi 2 chiều giữa enum StocktakeReasonType và chuỗi chuẩn API/DB.</summary>
public static class StocktakeReasonTypeExtensions
{
    public static string ToApiString(this StocktakeReasonType reasonType) => reasonType switch
    {
        StocktakeReasonType.Anomaly => "ANOMALY",
        StocktakeReasonType.OwnerRequest => "OWNER_REQUEST",
        StocktakeReasonType.InternalUse => "INTERNAL_USE",
        StocktakeReasonType.OffPosSale => "OFF_POS_SALE",
        StocktakeReasonType.CustomerReturn => "CUSTOMER_RETURN",
        _ => "PERIODIC"
    };

    public static bool TryParseApiReason(string? value, out StocktakeReasonType reasonType)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            reasonType = StocktakeReasonType.Periodic;
            return false;
        }

        switch (value.Trim().ToUpperInvariant())
        {
            case "PERIODIC":
            case "0":
                reasonType = StocktakeReasonType.Periodic;
                return true;
            case "ANOMALY":
            case "1":
                reasonType = StocktakeReasonType.Anomaly;
                return true;
            case "OWNER_REQUEST":
            case "2":
                reasonType = StocktakeReasonType.OwnerRequest;
                return true;
            case "INTERNAL_USE":
            case "3":
                reasonType = StocktakeReasonType.InternalUse;
                return true;
            case "OFF_POS_SALE":
            case "4":
                reasonType = StocktakeReasonType.OffPosSale;
                return true;
            case "CUSTOMER_RETURN":
            case "5":
                reasonType = StocktakeReasonType.CustomerReturn;
                return true;
            default:
                reasonType = StocktakeReasonType.Periodic;
                return false;
        }
    }

    public static StocktakeReasonType ParseOrDefault(string? value) =>
        TryParseApiReason(value, out var parsed) ? parsed : StocktakeReasonType.Periodic;
}
