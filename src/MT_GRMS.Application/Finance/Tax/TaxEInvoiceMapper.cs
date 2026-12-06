using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Entities.Finance;
using Riok.Mapperly.Abstractions;

namespace MT_GRMS.Application.Tax;

/// <summary>
/// Mapper sinh code lúc biên dịch bằng Riok.Mapperly cho Hóa đơn điện tử (EInvoice -&gt; EInvoiceDto).
/// Kiểm tra khớp toàn bộ trường đích ngay khi build, không suy đoán fallback giả.
/// </summary>
[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Target)]
internal static partial class TaxEInvoiceMapper
{
    public static EInvoiceDto ToDto(
        EInvoice invoice,
        string? branchName,
        string? orderCode,
        string? originalReferenceCode,
        IReadOnlyList<string> validationErrors) =>
        MapEInvoiceCore(
            invoice,
            string.IsNullOrWhiteSpace(branchName) ? null : branchName.Trim(),
            string.IsNullOrWhiteSpace(orderCode) ? null : orderCode.Trim(),
            string.IsNullOrWhiteSpace(originalReferenceCode) ? null : originalReferenceCode.Trim(),
            validationErrors.Count == 0,
            validationErrors);

    private static partial EInvoiceDto MapEInvoiceCore(
        EInvoice invoice,
        string? branchName,
        string? orderCode,
        string? originalReferenceCode,
        bool isValidForSePay,
        IReadOnlyList<string> validationErrors);
}
