namespace MT_GRMS.Domain.Constants;

/// <summary>
/// Tập hằng số chuẩn cho cột CashbookEntries.SourceType (nguồn phát sinh bút toán Sổ quỹ).
/// Tập trung tại một nơi duy nhất để loại bỏ magic string rải rác dễ gõ sai chính tả.
/// </summary>
public static class CashbookSourceTypes
{
    // --- Phiếu chủ cửa hàng lập trực tiếp & đảo phiếu ---
    public const string Manual = "MANUAL";
    public const string Compensating = "COMPENSATING";
    public const string Reversal = "REVERSAL";
    public const string Adjustment = "ADJUSTMENT";

    // --- Bán hàng POS ---
    public const string Pos = "POS";
    public const string PosSale = "POS_SALE";
    public const string ExchangeExtra = "EXCHANGE_EXTRA";
    public const string ReturnRefund = "RETURN_REFUND";
    /// <summary>Phiếu chi từ Két sắt khi Chủ cửa hàng thối lại tiền khách chuyển khoản thừa VietQR.</summary>
    public const string OverpaymentRefund = "OVERPAYMENT_REFUND";

    // --- Công nợ khách hàng & nhà cung cấp ---
    public const string Debt = "DEBT";
    public const string DebtRepayment = "DEBT_REPAYMENT";
    public const string SupplierPayment = "SUPPLIER_PAYMENT";
    public const string SupplierApPayment = "SUPPLIER_AP_PAYMENT";
    public const string ApPayment = "AP_PAYMENT";
    public const string GoodsReceipt = "GOODS_RECEIPT";
    public const string GoodsReceiptCancel = "GOODS_RECEIPT_CANCEL";
    public const string GoodsReceiptReturn = "GOODS_RECEIPT_RETURN";
    public const string PreorderCancelRefund = "PREORDER_CANCEL_REFUND";

    // --- Chi phí, lương & thuế ---
    public const string Expense = "EXPENSE";
    public const string ExpenseReversal = "EXPENSE_REVERSAL";
    public const string ShiftExpense = "SHIFT_EXPENSE";
    public const string Salary = "SALARY";
    public const string SalaryAdvance = "SALARY_ADVANCE";
    public const string Payslip = "PAYSLIP";
    public const string TaxPayment = "TAX_PAYMENT";

    // --- Chuyển quỹ nội bộ & luồng ca POS ---
    public const string InternalTransfer = "INTERNAL_TRANSFER";
    public const string CashDrop = "CASH_DROP";
    public const string BankDeposit = "BANK_DEPOSIT";
    public const string ShiftOpeningFloat = "SHIFT_OPENING_FLOAT";
    public const string ShiftCashIn = "SHIFT_CASH_IN";

    /// <summary>Kiểm tra bút toán có phải bút toán đảo/bù trừ hay không.</summary>
    public static bool IsReversal(string? sourceType) =>
        sourceType is Compensating or Reversal or ExpenseReversal;

    /// <summary>Kiểm tra bút toán có phải chuyển tiền nội bộ giữa các quỹ/két hay không.</summary>
    public static bool IsInternalTransfer(string? sourceType) =>
        sourceType is not null &&
        (string.Equals(sourceType, InternalTransfer, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(sourceType, CashDrop, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(sourceType, BankDeposit, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(sourceType, ShiftOpeningFloat, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(sourceType, ShiftCashIn, StringComparison.OrdinalIgnoreCase));
}
