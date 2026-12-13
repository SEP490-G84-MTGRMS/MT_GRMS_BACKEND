namespace MT_GRMS.Domain.Enums;

/// <summary>
/// Classification of financial accounts.
/// </summary>
public enum FinanceAccountType
{
    Till = 1,      // Két tiền mặt tại quầy
    Safe = 2,      // Két sắt chi nhánh
    Bank = 3       // Tài khoản ngân hàng
}

/// <summary>
/// Cashbook entry type (Receipt vs Disbursement).
/// </summary>
public enum CashbookEntryType
{
    Receipt = 1, // Thu tiền (Cash In)
    Payment = 2  // Chi tiền (Cash Out)
}

/// <summary>
/// Cashier shift status.
/// </summary>
public enum ShiftState
{
    Open = 1,         // Đang mở ca
    Closed = 2,       // Đã chốt ca Z-report
    Closing = 3,      // Đang tiến hành chốt ca
    ForceClosed = 4   // Buộc đóng ca bởi Chủ cửa hàng
}

/// <summary>
/// Loại biến động tiền mặt trong két ca làm việc.
/// </summary>
public enum CashMovementType
{
    IN = 1,  // Tiền vào két (nạp tiền lẻ, thu tiền...)
    OUT = 2  // Tiền ra khỏi két (chi vặt, rút nộp chủ...)
}

/// <summary>
/// Danh mục phân loại thu/chi tiền mặt tại quầy.
/// </summary>
public enum CashMovementCategory
{
    EXPENSE = 1,       // Chi vặt (mua đá, văn phòng phẩm...)
    CASH_DRAW = 2,     // Rút két nộp chủ cửa hàng / chuyển két an toàn
    CASH_DEPOSIT = 3,  // Nạp thêm tiền lẻ vào két
    RETURN_REFUND = 6  // Hoàn tiền mặt trả hàng cho khách tại quầy (giữ nguyên giá trị 6 để khớp DB)
}

/// <summary>
/// Trạng thái xác nhận bàn giao két giữa 2 ca liên tiếp.
/// </summary>
public enum HandoverStatus
{
    PENDING = 1,    // Chờ ca sau xác nhận
    CONFIRMED = 2,  // Ca sau xác nhận khớp tiền
    DISPUTED = 3    // Ca sau khiếu nại thiếu/sai tiền
}

public enum CashbookPostingStatus
{
    NotPosted = 1,
    Posted = 2
}

/// <summary>
/// Trạng thái phê duyệt của phiếu thu/chi ca POS.
/// </summary>
public enum CashMovementStatus
{
    Recorded = 1,        // Đã ghi nhận hiệu lực ngay (phiếu thu hoặc phiếu chi <= hạn mức, hoặc sau khi chủ duyệt)
    PendingApproval = 2, // Đang chờ chủ duyệt (phiếu chi > hạn mức)
    Rejected = 3,        // Chủ từ chối duyệt
    Cancelled = 4        // Nhân viên tự hủy khi đang pending
}

/// <summary>
/// Nhóm đối tượng nộp / nhận tiền trên bút toán Sổ quỹ (lưu dạng chuỗi trong DB qua HasConversion&lt;string&gt;).
/// </summary>
public enum CounterpartyType
{
    CUSTOMER = 1,      // Khách hàng
    SUPPLIER = 2,      // Nhà cung cấp
    EMPLOYEE = 3,      // Nhân viên
    TAX_AUTHORITY = 4, // Cơ quan thuế / Kho bạc nhà nước
    INTERNAL = 5,      // Nội bộ cửa hàng (chuyển két, chuyển quỹ, bàn giao ca)
    OTHER = 6          // Đối tượng khác
}
