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
