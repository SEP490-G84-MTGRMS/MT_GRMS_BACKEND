using System;
using System.Collections.Generic;
using System.Linq;

namespace MT_GRMS.Application.GoodsReceipts.Dtos;

/// <summary>Request tạo và hoàn tất phiếu trả hàng nhập cho Nhà cung cấp (theo phiếu nhập gốc hoặc trả trực tiếp theo tồn kho/lô).</summary>
public class CreateGoodsReceiptReturnRequest
{
    /// <summary>ID phiếu nhập hàng gốc (GoodsReceipts.Id). Null nếu lập phiếu trả trực tiếp theo sản phẩm &amp; lô tồn kho.</summary>
    public Guid? GoodsReceiptId { get; set; }

    /// <summary>ID chi nhánh (bắt buộc khi trả trực tiếp; khi gắn phiếu nhập gốc sẽ kế thừa từ phiếu nhập).</summary>
    public Guid? BranchId { get; set; }

    /// <summary>ID nhà cung cấp (bắt buộc khi trả trực tiếp; khi gắn phiếu nhập gốc sẽ kế thừa từ phiếu nhập).</summary>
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
    /// <summary>ID dòng chi tiết phiếu nhập gốc (GoodsReceiptDetails.Id) khi trả theo GRN; null khi trả trực tiếp theo tồn kho/lô.</summary>
    public Guid? GoodsReceiptDetailId { get; set; }

    /// <summary>ID sản phẩm (bắt buộc khi trả trực tiếp; tùy chọn khi trả theo GRN).</summary>
    public Guid? ProductId { get; set; }

    /// <summary>ID lớp tồn kho / lô cụ thể (BranchStocks.Id) cần xuất trả khi trả trực tiếp (bắt buộc với sản phẩm quản lý theo lô).</summary>
    public Guid? BranchStockId { get; set; }

    /// <summary>ID đơn vị tính xuất trả (tùy chọn; cho phép trả theo Hộp/Lốc/Thùng thuộc sản phẩm; để trống sẽ dùng ĐVT của dòng nhập gốc).</summary>
    public Guid? UnitId { get; set; }

    /// <summary>Tên đơn vị tính xuất trả (tùy chọn, hỗ trợ chọn BaseUnit khi BaseUnit chưa có bản ghi ProductUnit riêng).</summary>
    public string? UnitName { get; set; }

    /// <summary>Số lượng xuất trả theo đơn vị tính đã chọn (hỗ trợ decimal 3 chữ số lẻ cho hàng cân ký).</summary>
    public decimal ReturnQty { get; set; }

    /// <summary>
    /// Giá NCC đồng ý bù trên 1 đơn vị trả hàng (VNĐ).
    /// Null = mặc định bằng giá nhập gốc quy đổi theo ĐVT trả; cho phép bằng 0 (thu hồi không bù tiền).
    /// </summary>
    public decimal? ReturnUnitPrice { get; set; }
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
    public Guid? GoodsReceiptId { get; set; }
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
    /// <summary>Tổng giá trị xuất kho theo giá vốn bình quân tại thời điểm trả hàng.</summary>
    public decimal TotalInventoryOutValue => Lines.Sum(x => x.InventoryOutValue);

    /// <summary>Tổng chênh lệch tổn thất / lãi lỗ khi xuất trả (= TotalInventoryOutValue - TotalReturnAmount).</summary>
    public decimal TotalLossAmount => TotalInventoryOutValue - TotalReturnAmount;

    public List<GoodsReceiptReturnLineDto> Lines { get; set; } = new();
}

/// <summary>DTO trả về chi tiết từng dòng hàng hóa / lô hàng đã trả trong phiếu trả hàng nhập.</summary>
public class GoodsReceiptReturnLineDto
{
    public Guid Id { get; set; }
    public Guid? GoodsReceiptDetailId { get; set; }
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

    /// <summary>Giá vốn xuất kho trên 1 đơn vị cơ sở tại thời điểm trả hàng (giá vốn bình quân hiện tại).</summary>
    public decimal UnitCost { get; set; }

    /// <summary>Giá NCC đồng ý bù trên 1 đơn vị trả hàng.</summary>
    public decimal ReturnUnitPrice { get; set; }

    /// <summary>Thành tiền NCC đồng ý bù cho dòng hàng trả (= Math.Round(ReturnQty * ReturnUnitPrice, 2)).</summary>
    public decimal LineAmount { get; set; }

    /// <summary>Giá trị xuất kho của dòng trả (= Math.Round(BaseQty * UnitCost, 2)).</summary>
    public decimal InventoryOutValue => Math.Round(BaseQty * UnitCost, 2, MidpointRounding.AwayFromZero);

    /// <summary>Chênh lệch tổn thất phản ánh vào P&amp;L (= InventoryOutValue - LineAmount).</summary>
    public decimal LossAmount => InventoryOutValue - LineAmount;
}

/// <summary>Hạn mức trả hàng của một lớp tồn kho (BranchStock) đối với một Nhà cung cấp cụ thể tại chi nhánh.</summary>
public record SupplierStockAllowance(
    decimal ImportedBaseQty,
    decimal ReturnedBaseQty,
    decimal LatestPurchaseUnitCost);

/// <summary>DTO lô tồn kho còn khả dụng đã từng được nhập (COMPLETED) từ đúng Nhà cung cấp tại chi nhánh.</summary>
public class SupplierReturnableStockDto
{
    public Guid BranchStockId { get; set; }
    public Guid ProductId { get; set; }
    public string ProductCode { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string? Barcode { get; set; }
    public string BaseUnit { get; set; } = string.Empty;
    public bool HasBatches { get; set; }
    public bool SellRawByWeight { get; set; }
    public int? NearExpiryThresholdDays { get; set; }
    public string BatchCode { get; set; } = string.Empty;
    public DateTime? ExpiryDate { get; set; }

    /// <summary>Tồn thực tế hiện tại của lô trên BranchStocks (theo ĐV cơ sở).</summary>
    public decimal QuantityOnHand { get; set; }

    /// <summary>Tổng SL (theo ĐV cơ sở) đã từng nhập COMPLETED từ NCC này vào lớp tồn kho này.</summary>
    public decimal ImportedFromSupplierBaseQty { get; set; }

    /// <summary>Tổng SL (theo ĐV cơ sở) đã trả COMPLETED cho NCC này từ lớp tồn kho này.</summary>
    public decimal ReturnedToSupplierBaseQty { get; set; }

    /// <summary>Trần SL tối đa còn có thể trả cho NCC này (= min(QuantityOnHand, Imported - Returned)) theo ĐV cơ sở.</summary>
    public decimal MaxReturnableBaseQty { get; set; }

    /// <summary>Giá nhập thực tế gần nhất (trên 1 ĐV cơ sở) từ NCC này.</summary>
    public decimal LatestPurchaseUnitCost { get; set; }

    /// <summary>Giá vốn bình quân hiện tại của sản phẩm (trên 1 ĐV cơ sở).</summary>
    public decimal CostPrice { get; set; }

    public List<GoodsReceiptProductUnitOptionDto> AvailableUnits { get; set; } = new();
}
