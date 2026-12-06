using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Sales;

/// <summary>
/// Bảng Orders — Lưu hóa đơn bán lẻ POS, đơn chờ chuyển khoản VietQR, đơn đặt trước và phiếu đổi/trả.
/// </summary>
public class Order : ITenantEntity
{
    /// <summary>Khóa chính định danh đơn hàng (UUIDv7).</summary>
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    /// <summary>Mã gian hàng (Tenant) sở hữu đơn hàng.</summary>
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Khóa ngoại tới chi nhánh phát sinh đơn hàng.</summary>
    [Required]
    public Guid BranchId { get; set; }

    /// <summary>Khóa ngoại tới khách hàng thành viên (null nếu là khách lẻ).</summary>
    public Guid? CustomerId { get; set; }

    /// <summary>Khóa ngoại tới ca thu ngân đang mở (null khi Chủ cửa hàng bán không gắn ca).</summary>
    public Guid? ShiftId { get; set; }

    /// <summary>Snapshot tài khoản ngân hàng cũ được chọn khi tạo thanh toán chuyển khoản.</summary>
    public Guid? PaymentAccountId { get; set; }

    /// <summary>Khóa ngoại tới tài khoản tài chính (két / ngân hàng) nhận tiền của đơn.</summary>
    public Guid? FinanceAccountId { get; set; }

    /// <summary>Mã hiển thị hóa đơn (duy nhất theo TenantId, VD: HD..., PO..., DT...).</summary>
    [Required, MaxLength(50)]
    public string OrderCode { get; set; } = string.Empty;

    /// <summary>Thời điểm tạo đơn hàng (UTC).</summary>
    public DateTime OrderDate { get; set; } = DateTime.UtcNow;

    /// <summary>Ngày kinh doanh của chi nhánh (dùng để tổng hợp doanh thu cuối ngày).</summary>
    public DateOnly BusinessDate { get; set; }


    /// <summary>Tổng tiền hàng trước khi áp giảm giá cấp đơn.</summary>
    [Range(0, double.MaxValue)]
    public decimal TotalAmount { get; set; } = 0.00m;

    /// <summary>Tổng tiền giảm giá cấp đơn (khuyến mãi + voucher + đổi điểm + giảm tay).</summary>
    [Range(0, double.MaxValue)]
    public decimal DiscountAmount { get; set; } = 0.00m;

    /// <summary>Số tiền thực phải thu sau giảm giá.</summary>
    [Range(0, double.MaxValue)]
    public decimal FinalAmount { get; set; } = 0.00m;

    /// <summary>Tổng giá trị hàng khách trả (chỉ ghi trên phiếu đổi/trả DT...).</summary>
    [Range(0, double.MaxValue)]
    public decimal ReturnedAmount { get; set; } = 0.00m;

    /// <summary>Số tiền hoàn trả được cấn trừ trực tiếp vào công nợ khách hàng.</summary>
    [Range(0, double.MaxValue)]
    public decimal DebtOffsetAmount { get; set; } = 0.00m;

    /// <summary>Tiền khách đưa (CASH), tiền cọc (đặt trước) hoặc lũy kế tiền chuyển khoản (VIETQR).</summary>
    [Range(0, double.MaxValue)]
    public decimal DepositAmount { get; set; } = 0.00m;

    /// <summary>Phương thức thanh toán (CASH, VIETQR, BANK, TRANSFER, CREDIT, MIXED).</summary>
    [Required, MaxLength(50)]
    public string PaymentMethod { get; set; } = "CASH";

    /// <summary>Chi tiết phân bổ thanh toán kết hợp / trả trước ghi nợ dạng JSON ([{"method":"CASH","amount":...}]).</summary>
    [MaxLength(1000)]
    public string? PaymentSplitsJson { get; set; }

    /// <summary>Số tiền khách chuyển khoản VietQR dư so với số cần thanh toán của hóa đơn.</summary>
    [Range(0, double.MaxValue)]
    public decimal OverpaidAmount { get; set; } = 0.00m;

    /// <summary>Đánh dấu thu ngân đã thối lại tiền mặt từ két cho phần chuyển khoản dư hay chưa.</summary>
    public bool OverpaidRefunded { get; set; } = false;

    /// <summary>Trạng thái thanh toán (PAID, PENDING_PAYMENT, PARTIALLY_PAID, DEBT, REFUNDED, CANCELLED).</summary>
    [Required, MaxLength(30)]
    public string PaymentStatus { get; set; } = "PAID";

    /// <summary>Trạng thái vòng đời đơn hàng (Completed, PendingPayment, PendingPickup, Cancelled).</summary>
    [Required, MaxLength(30)]
    public string Status { get; set; } = "Completed";

    /// <summary>Tên thu ngân lập đơn.</summary>
    [MaxLength(150)]
    public string? CashierName { get; set; }

    /// <summary>Tên thu ngân bàn giao hoàn tất đơn đặt trước.</summary>
    [MaxLength(150)]
    public string? FulfilledByCashierName { get; set; }

    /// <summary>Thời điểm bàn giao hoàn tất đơn đặt trước (UTC).</summary>
    public DateTime? FulfilledAtUtc { get; set; }

    /// <summary>Thời gian hẹn khách đến nhận hàng (đơn đặt trước).</summary>
    public DateTime? ExpectedPickupDate { get; set; }

    /// <summary>Ghi chú đơn hàng, lý do hủy/đổi trả và các thẻ trạng thái nội bộ.</summary>
    [MaxLength(1000)]
    public string? Note { get; set; }

    [MaxLength(300)]
    public string? TaxExcludeReason { get; set; }

    /// <summary>ID chương trình khuyến mãi cấp đơn đã áp dụng.</summary>
    public Guid? AppliedPromotionId { get; set; }

    /// <summary>Mô tả tóm tắt các khuyến mãi đã áp dụng để hiển thị và in hóa đơn.</summary>
    [MaxLength(500)]
    public string? AppliedPromotionSummary { get; set; }

    /// <summary>Số tiền được giảm từ chương trình khuyến mãi tự động.</summary>
    [Range(0, double.MaxValue)]
    public decimal PromotionDiscountAmount { get; set; } = 0.00m;

    /// <summary>Mã voucher đã sử dụng cho đơn hàng.</summary>
    [MaxLength(100)]
    public string? AppliedVoucherCode { get; set; }

    /// <summary>Số tiền được giảm từ mã voucher.</summary>
    [Range(0, double.MaxValue)]
    public decimal VoucherDiscountAmount { get; set; } = 0.00m;

    /// <summary>Số điểm tích lũy khách đã quy đổi để trừ tiền trên đơn.</summary>
    [Range(0, int.MaxValue)]
    public int PointsRedeemed { get; set; } = 0;

    /// <summary>Số tiền được giảm tương ứng từ số điểm tích lũy đã đổi.</summary>
    [Range(0, double.MaxValue)]
    public decimal PointsDiscountAmount { get; set; } = 0.00m;

    /// <summary>ID người dùng tạo bản ghi.</summary>
    public Guid? CreatedBy { get; set; }

    /// <summary>Thời điểm tạo bản ghi (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Thời điểm cập nhật gần nhất (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Cờ xóa mềm.</summary>
    public bool IsDeleted { get; set; } = false;

    // ── Aliases tương thích ngược (không ánh xạ cột DB) ────────────────────────
    [NotMapped]
    public Guid StoreId { get => BranchId; set => BranchId = value; }

    [NotMapped]
    public decimal SubTotal { get => TotalAmount; set => TotalAmount = value; }

    [NotMapped]
    public PaymentMethod PaymentMethodEnum
    {
        get
        {
            if (Enum.TryParse<PaymentMethod>(PaymentMethod, true, out var parsed))
            {
                return parsed;
            }
            return Enums.PaymentMethod.Cash;
        }
        set => PaymentMethod = value.ToString().ToUpperInvariant();
    }

    [NotMapped]
    public PaymentStatus PaymentStatusEnum
    {
        get
        {
            if (Enum.TryParse<PaymentStatus>(PaymentStatus, true, out var parsed))
            {
                return parsed;
            }
            return Enums.PaymentStatus.Paid;
        }
        set => PaymentStatus = value.ToString().ToUpperInvariant();
    }

    [NotMapped]
    public ICollection<OrderDetail> Items { get => Details; set => Details = value; }

    // ── Khóa ngoại & Navigation ────────────────────────────────────────────────
    /// <summary>Chi nhánh phát sinh đơn hàng.</summary>
    [ForeignKey(nameof(BranchId))]
    public Branch? Branch { get; set; }

    /// <summary>Khách hàng mua đơn hàng.</summary>
    [ForeignKey(nameof(CustomerId))]
    public Customer? Customer { get; set; }

    /// <summary>Ca bán hàng gắn với đơn hàng.</summary>
    [ForeignKey(nameof(ShiftId))]
    public ShiftZReport? Shift { get; set; }

    /// <summary>Tài khoản tài chính nhận tiền của đơn hàng.</summary>
    [ForeignKey(nameof(FinanceAccountId))]
    public FinanceAccount? FinanceAccount { get; set; }

    /// <summary>Danh sách các dòng hàng hóa trong đơn.</summary>
    public ICollection<OrderDetail> Details { get; set; } = new List<OrderDetail>();
}

/// <summary>
/// Một dòng phân bổ thanh toán trong cột <see cref="Order.PaymentSplitsJson"/> (không phải bảng DB riêng).
/// </summary>
public sealed record OrderPaymentSplitEntry(string Method, decimal Amount);

/// <summary>
/// Helper đọc/ghi cột <see cref="Order.PaymentSplitsJson"/> để tách doanh thu tiền mặt, chuyển khoản và ghi nợ.
/// </summary>
public static class OrderPaymentSplitHelper
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>Chuẩn hóa tên phương thức thanh toán thành phần về CASH, BANK hoặc CREDIT.</summary>
    public static string NormalizeSplitMethod(string? method)
    {
        if (string.IsNullOrWhiteSpace(method))
        {
            return string.Empty;
        }

        var normalized = method.Trim().ToUpperInvariant();
        if (normalized == "CASH")
        {
            return "CASH";
        }
        if (normalized == "BANK" || normalized == "TRANSFER" || normalized == "VIETQR")
        {
            return "BANK";
        }
        if (normalized == "CREDIT" || normalized == "DEBT")
        {
            return "CREDIT";
        }
        return string.Empty;
    }

    /// <summary>Giải mã chuỗi JSON <see cref="Order.PaymentSplitsJson"/> thành danh sách dòng thanh toán hợp lệ.</summary>
    public static IReadOnlyList<OrderPaymentSplitEntry> ParseSplits(string? paymentSplitsJson)
    {
        if (string.IsNullOrWhiteSpace(paymentSplitsJson))
        {
            return Array.Empty<OrderPaymentSplitEntry>();
        }

        try
        {
            var raw = JsonSerializer.Deserialize<List<OrderPaymentSplitEntry>>(paymentSplitsJson, JsonOptions);
            if (raw == null || raw.Count == 0)
            {
                return Array.Empty<OrderPaymentSplitEntry>();
            }

            var result = new List<OrderPaymentSplitEntry>();
            foreach (var entry in raw)
            {
                var method = NormalizeSplitMethod(entry.Method);
                if (method.Length > 0 && entry.Amount > 0m)
                {
                    result.Add(new OrderPaymentSplitEntry(method, entry.Amount));
                }
            }
            return result;
        }
        catch (JsonException)
        {
            return Array.Empty<OrderPaymentSplitEntry>();
        }
    }

    /// <summary>Chuyển danh sách phân bổ thanh toán thành chuỗi JSON lưu vào <see cref="Order.PaymentSplitsJson"/>.</summary>
    public static string? SerializeSplits(IEnumerable<OrderPaymentSplitEntry>? splits)
    {
        if (splits == null)
        {
            return null;
        }

        var cleaned = new List<OrderPaymentSplitEntry>();
        foreach (var entry in splits)
        {
            var method = NormalizeSplitMethod(entry.Method);
            if (method.Length > 0 && entry.Amount > 0m)
            {
                cleaned.Add(new OrderPaymentSplitEntry(method, entry.Amount));
            }
        }

        if (cleaned.Count == 0)
        {
            return null;
        }

        return JsonSerializer.Serialize(cleaned, JsonOptions);
    }

    /// <summary>Lấy phần tiền mặt (CASH) thu được của đơn hàng.</summary>
    public static decimal GetCashAmount(Order order)
    {
        var splits = ParseSplits(order.PaymentSplitsJson);
        if (splits.Count > 0)
        {
            decimal total = 0m;
            foreach (var entry in splits)
            {
                if (entry.Method == "CASH")
                {
                    total += entry.Amount;
                }
            }
            return total;
        }

        if (NormalizeSplitMethod(order.PaymentMethod) == "CASH")
        {
            return order.FinalAmount;
        }
        return 0m;
    }

    /// <summary>Lấy phần chuyển khoản ngân hàng (BANK/VIETQR) của đơn hàng.</summary>
    public static decimal GetBankAmount(Order order)
    {
        var splits = ParseSplits(order.PaymentSplitsJson);
        if (splits.Count > 0)
        {
            decimal total = 0m;
            foreach (var entry in splits)
            {
                if (entry.Method == "BANK")
                {
                    total += entry.Amount;
                }
            }
            return total;
        }

        if (NormalizeSplitMethod(order.PaymentMethod) == "BANK")
        {
            return order.FinalAmount;
        }
        return 0m;
    }

    /// <summary>Lấy số tiền dự kiến phải chuyển khoản qua VietQR/ngân hàng của đơn hàng.</summary>
    public static decimal GetExpectedBankAmount(Order order)
    {
        return GetBankAmount(order);
    }

    /// <summary>Lấy phần công nợ ghi sổ (CREDIT) của đơn hàng.</summary>
    public static decimal GetDebtAmount(Order order)
    {
        var splits = ParseSplits(order.PaymentSplitsJson);
        if (splits.Count > 0)
        {
            decimal total = 0m;
            foreach (var entry in splits)
            {
                if (entry.Method == "CREDIT")
                {
                    total += entry.Amount;
                }
            }
            return total;
        }

        if (NormalizeSplitMethod(order.PaymentMethod) == "CREDIT")
        {
            return order.FinalAmount;
        }
        return 0m;
    }
}
