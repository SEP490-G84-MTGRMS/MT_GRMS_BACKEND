namespace MT_GRMS.Application.Tax;

/// <summary>
/// Service xuất báo cáo Excel tối giản: Tờ khai 01/TKN-CNKD hoặc 01/CNKD và Sổ doanh thu S1a/S2a-HKD.
/// </summary>
public interface ITaxExportService
{
    Task<byte[]> ExportTaxReportExcelAsync(int year, int? quarter = null, CancellationToken cancellationToken = default);
}
