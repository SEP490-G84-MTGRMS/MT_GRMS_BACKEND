using System;
using System.Collections.Generic;

namespace MT_GRMS.Application.GoodsReceipts.Dtos;

/// <summary>Request tạo và hoàn tất phiếu trả hàng nhập cho Nhà cung cấp (kế thừa từ phiếu nhập gốc).</summary>
public class CreateGoodsReceiptReturnRequest
{
    /// <summary>ID phiếu nhập hàng gốc (GoodsReceipts.Id) phát sinh trả hàng.</summary>
    public Guid GoodsReceiptId { get; set; }

    /// <summary>ID chi nhánh (tùy chọn; Backend luôn kế thừa từ phiếu nhập gốc và đối soát quyền chi nhánh).</summary>
    public Guid? BranchId { get; set; }

    /// <summary>ID nhà cung cấp (tùy chọn; Backend luôn kế thừa từ phiếu nhập gốc).</summary>
    public Guid? SupplierId { get; set; }

    /// <summary>Thời điểm trả hàng (tùy chọn; mặc định dùng UTC hiện tại trên máy chủ).</summary>
    public DateTime? ReturnDate { get; set; }

    /// <summary>Số tiền NCC hoàn lại ngay tại thời điểm trả hàng (0 = giảm trừ toàn bộ vào công nợ NCC).</summary>
    public decimal RefundAmount { get; set; } = 0m;

    /// <summary>Phương thức nhận tiền hoàn từ NCC: CASH | BANK_TRANSFER | null (khi RefundAmount == 0).</summary>
    public string? RefundMethod { get; set; }

    /// <summary>ID tài khoản quỹ/ngân hàng cụ thể để nhận tiền hoàn (nếu null, BE tự resolve theo RefundMethod).</summary>
    public Guid? CashbookAccountId { get; set; }

    /// <summary>Lý do / ghi chú trả hàng nhập.</summary>
    public string? Note { get; set; }

    /// <summary>Danh sách các dòng hàng hóa / lô hàng xuất trả (không trùng GoodsReceiptDetailId).</summary>
    public List<CreateGoodsReceiptReturnLineRequest> Lines { get; set; } = new();
}

/// <summary>Thông tin từng dòng sản phẩm / lô hàng xuất trả trong phiếu trả hàng nhập.</summary>
public class CreateGoodsReceiptReturnLineRequest
{
    /// <summary>ID dòng chi tiết phiếu nhập gốc (GoodsReceiptDetails.Id) để đối soát trần số lượng, lô và giá vốn thực tế.</summary>
    public Guid GoodsReceiptDetailId { get; set; }

    /// <summary>ID sản phẩm (tùy chọn; Backend tự xác thực và đọc Unit/ConversionRate/BranchStockId/UnitCost từ dòng nhập gốc).</summary>
    public Guid? ProductId { get; set; }

    /// <summary>Số lượng xuất trả theo đơn vị tính của dòng nhập gốc (hỗ trợ decimal 3 chữ số lẻ cho hàng cân ký).</summary>
    public decimal ReturnQty { get; set; }
}

/// <summary>Bộ lọc truy vấn danh sách phiếu trả hàng nhập có phân trang.</summary>
public class GoodsReceiptReturnQueryFilter
{
    public Guid? GoodsReceiptId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? SupplierId { get; set; }
    public string? Keyword { get; set; }
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

/// <summary>DTO trả về chi tiết / danh sách phiếu trả hàng nhập.</summary>
public class GoodsReceiptReturnDto
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public Guid GoodsReceiptId { get; set; }
    public string GoodsReceiptCode { get; set; } = string.Empty;
    public Guid BranchId { get; set; }
    public string BranchName { get; set; } = string.Empty;
    public Guid SupplierId { get; set; }
    public string SupplierCode { get; set; } = string.Empty;
    public string SupplierName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public decimal TotalReturnAmount { get; set; }
    public decimal RefundAmount { get; set; }

    /// <summary>Số tiền cấn trừ ròng vào công nợ NCC (= TotalReturnAmount - RefundAmount).</summary>
    public decimal DebtAdjustmentAmount => Math.Max(0m, TotalReturnAmount - RefundAmount);

    public string? RefundMethod { get; set; }
    public string? Note { get; set; }
    public int RowVersion { get; set; }
    public Guid? CreatedBy { get; set; }

    /// <summary>Họ tên người lập phiếu trả hàng nhập.</summary>
    public string? CreatedByName { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public List<GoodsReceiptReturnLineDto> Lines { get; set; } = new();
}

/// <summary>DTO trả về chi tiết từng dòng hàng hóa / lô hàng đã trả trong phiếu trả hàng nhập.</summary>
public class GoodsReceiptReturnLineDto
{
    public Guid Id { get; set; }
    public Guid GoodsReceiptDetailId { get; set; }
    public Guid ProductId { get; set; }
    public string ProductCode { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public Guid? UnitId { get; set; }
    public string UnitName { get; set; } = string.Empty;
    public decimal ConversionRate { get; set; }
    public Guid? BranchStockId { get; set; }
    public string? BatchCode { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public decimal ReturnQty { get; set; }

    /// <summary>Số lượng quy đổi về đơn vị cơ sở đã trừ trên BranchStocks (= ReturnQty * ConversionRate).</summary>
    public decimal BaseQty => ReturnQty * ConversionRate;

    /// <summary>Giá vốn thực tế trên 1 đơn vị cơ sở (kế thừa từ GoodsReceiptDetail.PurchaseUnitCost).</summary>
    public decimal UnitCost { get; set; }

    /// <summary>Thành tiền trả của dòng hàng (= Math.Round(ReturnQty * ConversionRate * UnitCost, 2)).</summary>
    public decimal LineAmount { get; set; }
}
