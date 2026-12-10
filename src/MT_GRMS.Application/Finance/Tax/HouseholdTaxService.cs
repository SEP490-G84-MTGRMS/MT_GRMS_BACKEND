using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Application.Tax.Validators;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Tax;

/// <summary>
/// Service xử lý nghiệp vụ Thuế Hộ kinh doanh tối giản (chuẩn NĐ 141/2026, NĐ 68/2026 &amp; TT 152/2025):
/// - Tự nhận diện Nhóm 1 (&lt;= 1 tỷ/năm: miễn thuế, 01/TKN-CNKD, S1a-HKD) và Nhóm 2 (&gt; 1 tỷ/năm: GTGT 1% toàn phần chịu thuế, TNCN 0,5% phần vượt 1 tỷ theo FIFO, 01/CNKD, S2a-HKD).
/// - Tính toán động 100% từ Orders, OrderDetails, CashbookEntries (lọc đối xứng) và EInvoices điều chỉnh (không dùng bảng Snapshot).
/// </summary>
public sealed class HouseholdTaxService : IHouseholdTaxService
{
    public const decimal ExemptionThresholdVnd = 1_000_000_000m;
    public const decimal RetailVatRate = 1.0m;
    public const decimal RetailPitRate = 0.5m;

    private readonly IHouseholdTaxRepository _repository;
    private readonly ITaxPeriodLockGuard _lockGuard;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;

    public HouseholdTaxService(
        IHouseholdTaxRepository repository,
        ITaxPeriodLockGuard lockGuard,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _lockGuard = lockGuard;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
    }

    public async Task<TaxProfileResponse> GetTaxProfileAsync(CancellationToken cancellationToken = default)
    {
        RequireOwner();
        var tenant = await _repository.GetCurrentTenantAsync(cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy thông tin cửa hàng.");
        var branch = await _repository.GetPrimaryActiveBranchAsync(cancellationToken);

        return BuildTaxProfileResponse(tenant, branch?.Address, branch?.Phone);
    }

    public async Task<TaxProfileResponse> UpdateTaxProfileAsync(
        UpdateTaxProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        await TaxRequestValidation.EnsureValidAsync(new UpdateTaxProfileRequestValidator(), request, cancellationToken);
        var tenant = await _repository.GetCurrentTenantAsync(cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy thông tin cửa hàng.");

        // 1. Cập nhật Mã số thuế và 4 trường cấu hình hồ sơ thuế ngay trên bảng Tenants
        var currentVnYearSuffix = (ConvertToVietnamDate(DateTime.UtcNow).Year % 100).ToString("D2");
        tenant.TaxCode = string.IsNullOrWhiteSpace(request.TaxCode)
            ? null
            : request.TaxCode.Trim();
        tenant.TaxAuthorityName = string.IsNullOrWhiteSpace(request.TaxAuthorityName)
            ? null
            : request.TaxAuthorityName.Trim();
        tenant.TaxSignerName = string.IsNullOrWhiteSpace(request.TaxSignerName)
            ? null
            : request.TaxSignerName.Trim();
        tenant.DefaultInvoiceSymbol = string.IsNullOrWhiteSpace(request.DefaultInvoiceSymbol)
            ? $"2C{currentVnYearSuffix}MMT"
            : request.DefaultInvoiceSymbol.Trim().ToUpperInvariant();
        tenant.TaxApprovedDate = request.TaxApprovedDate;

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var branch = await _repository.GetPrimaryActiveBranchAsync(cancellationToken);
        return BuildTaxProfileResponse(tenant, branch?.Address, branch?.Phone);
    }

    public async Task<HouseholdTaxSummaryResponse> GetTaxSummaryAsync(
        int year,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        ValidateYear(year);

        // 1. Tải toàn bộ nguồn dữ liệu gốc của năm (POS, thu ngoài POS đã lọc đối xứng, HĐĐT điều chỉnh và trạng thái nộp kỳ)
        var source = await _repository.GetAnnualTaxSourceDataAsync(year, cancellationToken);
        var todayVn = ConvertToVietnamDate(DateTime.UtcNow);
        var filingsByQuarter = source.Filings.ToDictionary(f => f.Quarter);

        // 2. Gom số liệu gốc theo từng Quý 1..4 (quy đổi giờ UTC -> giờ Việt Nam UTC+7)
        var posNetByQ = new decimal[5];
        var vatTaxableByQ = new decimal[5];
        var vatNonTaxableByQ = new decimal[5];
        var cashbookByQ = new decimal[5];
        var adjDeltaByQ = new decimal[5];
        var adjCountByQ = new int[5];

        var branchAccum = new Dictionary<Guid, (string Code, string Name, decimal VatTaxable, decimal VatNonTaxable)>();

        void AddBranchRevenue(Guid branchId, string code, string name, decimal taxable, decimal nonTaxable, bool allowUnassigned = false)
        {
            if (branchId == Guid.Empty && !allowUnassigned) return;
            if (!branchAccum.TryGetValue(branchId, out var current))
            {
                current = (code, name, 0m, 0m);
            }
            branchAccum[branchId] = (
                current.Code,
                current.Name,
                current.VatTaxable + taxable,
                current.VatNonTaxable + nonTaxable);
        }

        // 2a. Doanh thu bán lẻ POS hợp lệ (không clamp theo từng đơn để giữ nguyên khấu trừ phiếu trả hàng DT...)
        foreach (var order in source.Orders)
        {
            var localDate = ConvertToVietnamDate(order.OrderDateUtc);
            var q = (localDate.Month - 1) / 3 + 1;
            var netOrder = order.GrossAmount - order.DiscountAmount - order.ReturnAmount;

            posNetByQ[q] += netOrder;
            vatTaxableByQ[q] += order.VatTaxableAmount;
            vatNonTaxableByQ[q] += order.VatNonTaxableAmount;
            AddBranchRevenue(order.BranchId, order.BranchCode, order.BranchName, order.VatTaxableAmount, order.VatNonTaxableAmount);
        }

        // 2b. Thu bán hàng ngoài POS từ Sổ quỹ (IsTaxApplicable = true, mặc định tính doanh thu bán lẻ chịu GTGT 1%)
        foreach (var entry in source.CashbookReceipts)
        {
            var localDate = ConvertToVietnamDate(entry.OccurredAtUtc);
            var q = (localDate.Month - 1) / 3 + 1;

            cashbookByQ[q] += entry.NetAmount;
            vatTaxableByQ[q] += entry.NetAmount;
            if (entry.BranchId.HasValue)
            {
                AddBranchRevenue(entry.BranchId.Value, entry.BranchCode, entry.BranchName, entry.NetAmount, 0m);
            }
            else
            {
                AddBranchRevenue(Guid.Empty, "ALL", "Toàn hệ thống", entry.NetAmount, 0m, allowUnassigned: true);
            }
        }

        // 2c. Hóa đơn điện tử điều chỉnh (định tuyến về đúng quý của hóa đơn gốc theo nguyên tắc khai bổ sung)
        foreach (var adj in source.Adjustments)
        {
            var signedDelta = adj.AdjustmentType switch
            {
                EInvoiceAdjustmentType.Increase => adj.Amount,
                EInvoiceAdjustmentType.Decrease => -adj.Amount,
                _ => 0m
            };

            var q = (adj.OriginInvoiceDate.Month - 1) / 3 + 1;
            adjDeltaByQ[q] += signedDelta;
            adjCountByQ[q] += 1;

            if (adj.VatTaxable)
            {
                vatTaxableByQ[q] += signedDelta;
                AddBranchRevenue(adj.BranchId, adj.BranchCode, adj.BranchName, signedDelta, 0m);
            }
            else
            {
                vatNonTaxableByQ[q] += signedDelta;
                AddBranchRevenue(adj.BranchId, adj.BranchCode, adj.BranchName, 0m, signedDelta);
            }
        }

        // 3. Xác định Nhóm 1/2 từ tổng đại số cả năm (khớp OperationalReminderWorker và bảng phân bổ chi nhánh)
        var totalPosNet = Math.Max(0m, posNetByQ.Skip(1).Sum());
        var totalOffPos = Math.Max(0m, cashbookByQ.Skip(1).Sum());
        var totalAdjDelta = adjDeltaByQ.Skip(1).Sum();
        var rawAnnualRevenue = vatTaxableByQ.Skip(1).Sum() + vatNonTaxableByQ.Skip(1).Sum();
        var consolidatedAnnualRevenue = Math.Max(0m, rawAnnualRevenue);
        var isGroup2 = consolidatedAnnualRevenue > ExemptionThresholdVnd;

        var group = isGroup2 ? HouseholdTaxGroup.Group2_RevenuePercent : HouseholdTaxGroup.Group1_Exempt;
        var groupLabel = isGroup2
            ? "Nhóm 2: Doanh thu vượt 1 tỷ/năm — Kê khai theo tỷ lệ % doanh thu"
            : "Nhóm 1: Doanh thu từ 1 tỷ/năm trở xuống — Miễn thuế GTGT và TNCN";
        var formCode = isGroup2 ? "01/CNKD" : "01/TKN-CNKD";
        var bookCode = isGroup2 ? "S2a-HKD" : "S1a-HKD";

        // 4. Tính thuế lũy kế từng quý (bù trừ quý hoàn trả âm trong năm):
        // Bảo toàn tuyệt đối: Sum(4 quý) == Cả năm ở mọi chỉ tiêu (Doanh thu, Chịu GTGT, Miễn TNCN 1 tỷ, Chịu TNCN, Thuế phải nộp).
        var quarters = new List<QuarterlyTaxBreakdownDto>(4);
        decimal cumRawRev = 0m;
        decimal cumRawVatTaxable = 0m;
        decimal prevClampedRev = 0m;
        decimal prevClampedVatTaxable = 0m;
        decimal prevClampedVatNonTaxable = 0m;
        decimal prevVatAmount = 0m;
        decimal prevPitQuotaUsed = 0m;
        decimal prevPitTaxable = 0m;
        decimal prevPitAmount = 0m;

        for (var q = 1; q <= 4; q++)
        {
            cumRawRev += vatTaxableByQ[q] + vatNonTaxableByQ[q];
            cumRawVatTaxable += vatTaxableByQ[q];

            var currClampedRev = Math.Max(0m, cumRawRev);
            var currClampedVatTaxable = Math.Clamp(cumRawVatTaxable, 0m, currClampedRev);
            var currClampedVatNonTaxable = currClampedRev - currClampedVatTaxable;

            var currVatAmount = isGroup2
                ? Math.Round(currClampedVatTaxable * (RetailVatRate / 100m), 0, MidpointRounding.AwayFromZero)
                : 0m;
            var currPitQuotaUsed = isGroup2
                ? Math.Min(currClampedRev, ExemptionThresholdVnd)
                : currClampedRev;
            var currPitTaxable = isGroup2
                ? Math.Max(0m, currClampedRev - currPitQuotaUsed)
                : 0m;
            var currPitAmount = isGroup2
                ? Math.Round(currPitTaxable * (RetailPitRate / 100m), 0, MidpointRounding.AwayFromZero)
                : 0m;

            var qRevenue = currClampedRev - prevClampedRev;
            var qVatTaxable = currClampedVatTaxable - prevClampedVatTaxable;
            var qVatNonTaxable = currClampedVatNonTaxable - prevClampedVatNonTaxable;
            var qVatAmount = currVatAmount - prevVatAmount;
            var qQuotaUsed = currPitQuotaUsed - prevPitQuotaUsed;
            var qPitTaxable = currPitTaxable - prevPitTaxable;
            var qPitAmount = currPitAmount - prevPitAmount;

            prevClampedRev = currClampedRev;
            prevClampedVatTaxable = currClampedVatTaxable;
            prevClampedVatNonTaxable = currClampedVatNonTaxable;
            prevVatAmount = currVatAmount;
            prevPitQuotaUsed = currPitQuotaUsed;
            prevPitTaxable = currPitTaxable;
            prevPitAmount = currPitAmount;

            filingsByQuarter.TryGetValue(q, out var qFiling);
            var qStatus = qFiling?.Status ?? TaxFilingStatus.Unsubmitted;
            var qDeadline = GetFilingDeadlineLocal(year, q);
            var qOverdue = isGroup2 && qStatus != TaxFilingStatus.Submitted && todayVn > qDeadline;

            quarters.Add(new QuarterlyTaxBreakdownDto(
                Year: year,
                Quarter: q,
                QuarterLabel: $"Quý {q}/{year}",
                PosNetRevenue: posNetByQ[q],
                OffPosTaxableRevenue: cashbookByQ[q],
                AdjustmentNetDelta: adjDeltaByQ[q],
                AdjustmentsCount: adjCountByQ[q],
                TotalRevenue: qRevenue,
                VatTaxableRevenue: qVatTaxable,
                VatNonTaxableRevenue: qVatNonTaxable,
                VatAmount: qVatAmount,
                PitExemptQuotaUsed: qQuotaUsed,
                PitTaxableRevenue: qPitTaxable,
                PitAmount: qPitAmount,
                TotalTaxAmount: qVatAmount + qPitAmount,
                FilingStatus: qStatus,
                FiledAtUtc: qFiling?.FiledAtUtc,
                FilingDeadlineLocal: qDeadline,
                IsOverdue: qOverdue));
        }

        // 5. Tổng hợp cả năm
        var totalVatTaxable = quarters.Sum(x => x.VatTaxableRevenue);
        var totalVatNonTaxable = quarters.Sum(x => x.VatNonTaxableRevenue);
        var totalVatAmount = quarters.Sum(x => x.VatAmount);
        var totalPitQuotaUsed = quarters.Sum(x => x.PitExemptQuotaUsed);
        var totalPitTaxable = quarters.Sum(x => x.PitTaxableRevenue);
        var totalPitAmount = quarters.Sum(x => x.PitAmount);
        var totalTaxAmount = totalVatAmount + totalPitAmount;

        filingsByQuarter.TryGetValue(0, out var annualFilingEntity);
        var annualDeadline = GetFilingDeadlineLocal(year, 0);
        var annualStatus = annualFilingEntity?.Status ?? TaxFilingStatus.Unsubmitted;
        var annualFiling = new TaxPeriodFilingDto(
            Year: year,
            Quarter: 0,
            PeriodLabel: $"Cả năm {year}",
            Status: annualStatus,
            FiledAtUtc: annualFilingEntity?.FiledAtUtc,
            DeadlineLocal: annualDeadline,
            IsOverdue: !isGroup2 && annualStatus != TaxFilingStatus.Submitted && todayVn > annualDeadline);

        // 6. Phân bổ doanh thu và ước tính thuế tham khảo theo chi nhánh bán hàng
        var branchBreakdowns = branchAccum.Select(kvp =>
        {
            var total = Math.Max(0m, kvp.Value.VatTaxable + kvp.Value.VatNonTaxable);
            var taxable = Math.Clamp(kvp.Value.VatTaxable, 0m, total);
            var nonTaxable = total - taxable;
            var estVat = isGroup2 ? Math.Round(taxable * (RetailVatRate / 100m), 0, MidpointRounding.AwayFromZero) : 0m;
            var estPit = isGroup2 && consolidatedAnnualRevenue > 0m
                ? Math.Round(totalPitAmount * (total / consolidatedAnnualRevenue), 0, MidpointRounding.AwayFromZero)
                : 0m;

            return new BranchTaxBreakdownDto(
                BranchId: kvp.Key,
                BranchCode: kvp.Value.Code,
                BranchName: kvp.Value.Name,
                VatTaxableRevenue: taxable,
                VatNonTaxableRevenue: nonTaxable,
                TotalRevenue: total,
                EstimatedVatAmount: estVat,
                EstimatedPitAmount: estPit);
        })
        .OrderByDescending(b => b.TotalRevenue)
        .ToList();

        return new HouseholdTaxSummaryResponse(
            Year: year,
            HouseholdGroup: group,
            HouseholdGroupLabel: groupLabel,
            DeclarationFormCode: formCode,
            AccountingBookCode: bookCode,
            ExemptionThreshold: ExemptionThresholdVnd,
            ConsolidatedAnnualRevenue: consolidatedAnnualRevenue,
            PosNetRevenue: totalPosNet,
            OffPosTaxableRevenue: totalOffPos,
            AdjustmentNetDelta: totalAdjDelta,
            VatTaxableRevenue: totalVatTaxable,
            VatNonTaxableRevenue: totalVatNonTaxable,
            TotalVatAmount: totalVatAmount,
            PitExemptQuotaUsed: totalPitQuotaUsed,
            PitTaxableRevenue: totalPitTaxable,
            TotalPitAmount: totalPitAmount,
            TotalTaxAmount: totalTaxAmount,
            AnnualFiling: annualFiling,
            Quarters: quarters,
            BranchBreakdowns: branchBreakdowns);
    }

    public Task<PagedResult<TaxRevenueBookRowDto>> GetRevenueBookPageAsync(
        TaxRevenueBookQuery query,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        ValidateYear(query.Year);
        if (query.Quarter is < 1 or > 4)
            throw new BusinessException("INVALID_TAX_PERIOD", "Quý tra cứu sổ doanh thu phải nằm trong khoảng từ 1 đến 4.");

        return _repository.GetRevenueBookPageAsync(query, cancellationToken);
    }

    public async Task ExcludeOrderFromTaxAsync(
        Guid orderId,
        ExcludeOrderFromTaxRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        await TaxRequestValidation.EnsureValidAsync(new ExcludeOrderFromTaxRequestValidator(), request, cancellationToken);

        var order = await _repository.GetOrderByIdForUpdateAsync(orderId, cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy đơn hàng cần loại bỏ.");

        if (!string.Equals(order.Status, "Completed", StringComparison.OrdinalIgnoreCase))
            throw new BusinessException("ORDER_NOT_COMPLETED", "Chỉ có thể loại trừ đơn hàng đã hoàn tất khỏi sổ doanh thu.");

        if (await _repository.HasActiveEInvoiceForOrderAsync(orderId, cancellationToken))
            throw new BusinessException("ORDER_HAS_EINVOICE", "Đơn hàng này đã lập hóa đơn điện tử nên không thể loại trừ khỏi sổ doanh thu. Vui lòng xóa bản nháp hóa đơn trước hoặc lập hóa đơn điều chỉnh nếu đã nộp.");

        await _lockGuard.ValidateTaxPeriodUnlockedAsync(order.OrderDate, "loại trừ đơn hàng khỏi sổ thuế", cancellationToken);

        order.TaxExcludeReason = request.Reason.Trim();
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task RestoreOrderToTaxAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        RequireOwner();
        var order = await _repository.GetOrderByIdForUpdateAsync(orderId, cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy đơn hàng cần khôi phục.");

        await _lockGuard.ValidateTaxPeriodUnlockedAsync(order.OrderDate, "khôi phục đơn hàng vào sổ thuế", cancellationToken);

        order.TaxExcludeReason = null;
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task<TaxPeriodFilingDto> UpdatePeriodFilingStatusAsync(
        UpdatePeriodFilingStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        await TaxRequestValidation.EnsureValidAsync(new UpdatePeriodFilingStatusRequestValidator(), request, cancellationToken);

        if (request.Quarter == 0 && request.Status == TaxFilingStatus.Submitted)
        {
            var source = await _repository.GetAnnualTaxSourceDataAsync(request.Year, cancellationToken);
            if (ComputeConsolidatedAnnualRevenue(source) > ExemptionThresholdVnd)
            {
                throw new BusinessException(
                    "INVALID_TAX_PERIOD",
                    $"Năm {request.Year} thuộc Nhóm 2 (kê khai theo từng quý 1–4), không thể đánh dấu nộp kỳ cả năm.");
            }
        }

        var existing = await _repository.GetPeriodFilingAsync(request.Year, request.Quarter, cancellationToken);
        var nowUtc = DateTime.UtcNow;

        if (existing == null)
        {
            existing = new TaxPeriodFiling
            {
                TenantId = _tenantContext.CurrentTenantId,
                Year = request.Year,
                Quarter = request.Quarter,
                Status = request.Status,
                FiledAtUtc = request.Status == TaxFilingStatus.Submitted ? nowUtc : null,
                CreatedBy = _tenantContext.CurrentUserId == Guid.Empty ? null : _tenantContext.CurrentUserId
            };
            await _repository.AddPeriodFilingAsync(existing, cancellationToken);
        }
        else
        {
            existing.Status = request.Status;
            existing.FiledAtUtc = request.Status == TaxFilingStatus.Submitted ? nowUtc : null;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var todayVn = ConvertToVietnamDate(nowUtc);
        var deadline = GetFilingDeadlineLocal(request.Year, request.Quarter);
        var label = request.Quarter == 0 ? $"Cả năm {request.Year}" : $"Quý {request.Quarter}/{request.Year}";

        return new TaxPeriodFilingDto(
            Year: request.Year,
            Quarter: request.Quarter,
            PeriodLabel: label,
            Status: existing.Status,
            FiledAtUtc: existing.FiledAtUtc,
            DeadlineLocal: deadline,
            IsOverdue: existing.Status != TaxFilingStatus.Submitted && todayVn > deadline);
    }

    /// <summary>
    /// Tính tổng doanh thu hợp nhất cả năm (clamp &gt;= 0 theo từng quý) dùng chung giữa GetTaxSummaryAsync và TaxPeriodLockGuard.
    /// </summary>
    public static decimal ComputeConsolidatedAnnualRevenue(AnnualTaxSourceData source)
    {
        var vatTaxableByQ = new decimal[5];
        var vatNonTaxableByQ = new decimal[5];

        foreach (var order in source.Orders)
        {
            var q = (ConvertToVietnamDate(order.OrderDateUtc).Month - 1) / 3 + 1;
            vatTaxableByQ[q] += order.VatTaxableAmount;
            vatNonTaxableByQ[q] += order.VatNonTaxableAmount;
        }

        foreach (var entry in source.CashbookReceipts)
        {
            var q = (ConvertToVietnamDate(entry.OccurredAtUtc).Month - 1) / 3 + 1;
            vatTaxableByQ[q] += entry.NetAmount;
        }

        foreach (var adj in source.Adjustments)
        {
            var signedDelta = adj.AdjustmentType switch
            {
                EInvoiceAdjustmentType.Increase => adj.Amount,
                EInvoiceAdjustmentType.Decrease => -adj.Amount,
                _ => 0m
            };

            var q = (adj.OriginInvoiceDate.Month - 1) / 3 + 1;
            if (adj.VatTaxable) vatTaxableByQ[q] += signedDelta;
            else vatNonTaxableByQ[q] += signedDelta;
        }

        var total = 0m;
        for (var q = 1; q <= 4; q++)
        {
            total += vatTaxableByQ[q] + vatNonTaxableByQ[q];
        }

        return Math.Max(0m, total);
    }

    public static TimeZoneInfo GetVietnamTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
        }
    }

    public static DateTime ConvertToVietnamDateTime(DateTime dateTime)
    {
        var utc = dateTime.Kind switch
        {
            DateTimeKind.Utc => dateTime,
            DateTimeKind.Local => dateTime.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)
        };
        return TimeZoneInfo.ConvertTimeFromUtc(utc, GetVietnamTimeZone());
    }

    public static DateOnly ConvertToVietnamDate(DateTime dateTime)
    {
        return DateOnly.FromDateTime(ConvertToVietnamDateTime(dateTime));
    }

    /// <summary>
    /// Hạn nộp tờ khai theo Luật Quản lý thuế &amp; Điều 8 NĐ 68/2026:
    /// Quý 1: 30/04, Quý 2: 31/07, Quý 3: 31/10, Quý 4 &amp; Cả năm Nhóm 1: 31/01 năm sau (dời sang Thứ Hai nếu trùng cuối tuần).
    /// </summary>
    public static DateOnly GetFilingDeadlineLocal(int year, int quarter)
    {
        var statutory = quarter switch
        {
            1 => new DateOnly(year, 4, 30),
            2 => new DateOnly(year, 7, 31),
            3 => new DateOnly(year, 10, 31),
            _ => new DateOnly(year + 1, 1, 31)
        };

        return statutory.DayOfWeek switch
        {
            DayOfWeek.Saturday => statutory.AddDays(2),
            DayOfWeek.Sunday => statutory.AddDays(1),
            _ => statutory
        };
    }

    private static TaxProfileResponse BuildTaxProfileResponse(
        Domain.Entities.SaaS.Tenant tenant,
        string? branchAddress,
        string? branchPhone)
    {
        var location = !string.IsNullOrWhiteSpace(tenant.Address) ? tenant.Address! : (branchAddress ?? string.Empty);
        var phone = !string.IsNullOrWhiteSpace(tenant.Hotline) ? tenant.Hotline! : (branchPhone ?? string.Empty);
        var currentVnYearSuffix = (ConvertToVietnamDate(DateTime.UtcNow).Year % 100).ToString("D2");
        var symbol = string.IsNullOrWhiteSpace(tenant.DefaultInvoiceSymbol)
            ? $"2C{currentVnYearSuffix}MMT"
            : tenant.DefaultInvoiceSymbol!;

        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(tenant.Name)) missing.Add("Tên hộ kinh doanh");
        if (string.IsNullOrWhiteSpace(tenant.TaxCode)) missing.Add("Mã số thuế");
        if (string.IsNullOrWhiteSpace(location)) missing.Add("Địa chỉ kinh doanh");
        if (string.IsNullOrWhiteSpace(tenant.TaxAuthorityName)) missing.Add("Cơ quan thuế quản lý");
        if (string.IsNullOrWhiteSpace(tenant.TaxSignerName)) missing.Add("Người đại diện ký");

        return new TaxProfileResponse(
            TaxpayerName: tenant.Name ?? string.Empty,
            TaxCode: tenant.TaxCode ?? string.Empty,
            BusinessLocation: location,
            PhoneNumber: phone,
            TaxAuthorityName: tenant.TaxAuthorityName,
            TaxSignerName: tenant.TaxSignerName,
            DefaultInvoiceSymbol: symbol,
            TaxApprovedDate: tenant.TaxApprovedDate,
            IsProfileComplete: missing.Count == 0,
            MissingFields: missing);
    }

    private static void ValidateYear(int year)
    {
        if (year < 2020 || year > 2100)
            throw new BusinessException("INVALID_TAX_PERIOD", "Năm tính thuế phải nằm trong khoảng từ 2020 đến 2100.");
    }

    private void RequireOwner() => TenantRoleGuard.RequireStoreOwner(_tenantContext, "thuế hộ kinh doanh");
}
