using System.Text.RegularExpressions;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Application.Tax.Validators;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Tax;

/// <summary>
/// Service quản lý Hóa đơn điện tử bán hàng HKD (mẫu 2 chuẩn SePay eInvoice Sandbox &amp; NĐ 70/2025):
/// - Vòng đời 2 trạng thái tối giản: Chưa nộp (Unsubmitted) -&gt; Đã nộp (Submitted, bất biến).
/// - Chỉ giữ 1 cơ chế sửa sai duy nhất theo NĐ 70/2025: Lập Hóa đơn điều chỉnh (tăng / giảm / thông tin 0đ).
/// - Kiểm duyệt chặt chuẩn SePay trước khi xuất JSON/Excel (Hard-Block nếu còn hóa đơn không hợp lệ).
/// </summary>
public sealed class EInvoiceService : IEInvoiceService
{
    private static readonly Regex InvoiceSymbolRegex = new(@"^2C(\d{2})[A-Z0-9]{1,6}$", RegexOptions.Compiled);
    private static readonly Regex TaxCodeRegex = new(@"^(\d{10}(-\d{3})?|\d{13})$", RegexOptions.Compiled);
    private static readonly Regex CccdRegex = new(@"^\d{12}$", RegexOptions.Compiled);
    private static readonly HashSet<string> ValidPaymentMethods = ["TM", "CK", "TM/CK", "KHAC"];

    private readonly IEInvoiceRepository _repository;
    private readonly IHouseholdTaxRepository _taxRepository;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITaxPeriodLockGuard? _lockGuard;

    public EInvoiceService(
        IEInvoiceRepository repository,
        IHouseholdTaxRepository taxRepository,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork,
        ITaxPeriodLockGuard? lockGuard = null)
    {
        _repository = repository;
        _taxRepository = taxRepository;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
        _lockGuard = lockGuard;
    }

    public async Task<EInvoicePagedResult> GetPageAsync(
        EInvoiceQuery query,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        ValidateDateFilters(query.Year, query.Quarter, query.FromDate, query.ToDate);
        ValidateFilterEnums(query.SubmissionStatus, query.Nature);

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);

        if (query.OnlyInvalid)
        {
            // Tải theo từng lô 200 bản ghi để kiểm duyệt đầy đủ không bỏ sót hóa đơn lỗi
            var allInvalid = await CollectAllInvalidInvoicesAsync(query, cancellationToken);

            return new EInvoicePagedResult
            {
                Items = allInvalid.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
                Page = page,
                PageSize = pageSize,
                TotalItems = allInvalid.Count,
                TotalInvalidCount = allInvalid.Count
            };
        }

        var (items, total) = await _repository.GetPagedAsync(query, cancellationToken);
        var dtos = await BuildInvoiceDtosAsync(items, cancellationToken);

        var totalInvalidCount = page == 1 && items.Count == total
            ? dtos.Count(x => !x.IsValidForSePay)
            : (await CollectAllInvalidInvoicesAsync(query, cancellationToken)).Count;

        return new EInvoicePagedResult
        {
            Items = dtos,
            Page = page,
            PageSize = pageSize,
            TotalItems = total,
            TotalInvalidCount = totalInvalidCount
        };
    }

    private async Task<List<EInvoiceDto>> CollectAllInvalidInvoicesAsync(
        EInvoiceQuery query,
        CancellationToken cancellationToken)
    {
        var allInvalid = new List<EInvoiceDto>();
        var batchPage = 1;
        int totalCandidates;
        do
        {
            var (candidates, totalCount) = await _repository.GetPagedAsync(
                query with { Page = batchPage, PageSize = 200 },
                cancellationToken);
            totalCandidates = totalCount;
            if (candidates.Count == 0) break;

            var evaluated = await BuildInvoiceDtosAsync(candidates, cancellationToken);
            allInvalid.AddRange(evaluated.Where(x => !x.IsValidForSePay));
            batchPage++;
        }
        while ((batchPage - 1) * 200 < totalCandidates);

        return allInvalid;
    }

    public async Task<EInvoiceDetailDto> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        RequireOwner();
        var invoice = await _repository.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy hóa đơn điện tử.");

        var dto = (await BuildInvoiceDtosAsync([invoice], cancellationToken))[0];
        IReadOnlyList<OrderDetail>? details = null;
        if (invoice.Nature == EInvoiceNature.Original && invoice.OrderId.HasValue)
            details = await _repository.GetOrderDetailsByOrderIdAsync(invoice.OrderId.Value, cancellationToken);

        return new EInvoiceDetailDto(dto, BuildInvoiceItemsFromDetails(invoice, details));
    }

    public async Task<EInvoiceDto> CreateFromOrderAsync(
        CreateEInvoiceFromOrderRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        await TaxRequestValidation.EnsureValidAsync(new CreateEInvoiceFromOrderRequestValidator(), request, cancellationToken);
        var order = await _repository.GetOrderWithDetailsAsync(request.OrderId, cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy đơn hàng để lập hóa đơn điện tử.");

        if (!string.Equals(order.Status, "Completed", StringComparison.OrdinalIgnoreCase))
        {
            var code = string.Equals(order.Status, "Cancelled", StringComparison.OrdinalIgnoreCase)
                ? "ORDER_CANCELLED"
                : "ORDER_NOT_COMPLETED";
            throw new BusinessException(code, "Chỉ được lập hóa đơn điện tử cho đơn hàng đã hoàn thành.");
        }
        if (!string.IsNullOrWhiteSpace(order.TaxExcludeReason))
            throw new BusinessException("ORDER_EXCLUDED", "Đơn hàng nội bộ đã bị loại trừ khỏi sổ thuế nên không thể lập hóa đơn điện tử.");
        if (await _repository.ExistsForOrderAsync(order.Id, cancellationToken))
            throw new BusinessException("EINVOICE_EXISTS_FOR_ORDER", "Đơn hàng này đã có hóa đơn điện tử gốc. Vui lòng xem lại hoặc lập hóa đơn điều chỉnh.");

        var branch = await _repository.GetBranchAsync(order.BranchId, cancellationToken)
            ?? throw new BusinessException("BRANCH_INVALID", "Không tìm thấy chi nhánh phát hành hóa đơn.");
        if (!branch.IsActive)
            throw new BusinessException("BRANCH_INACTIVE", "Chi nhánh đã ngừng hoạt động nên không thể phát hành hóa đơn điện tử.");

        var tenant = await _taxRepository.GetCurrentTenantAsync(cancellationToken);
        var netAmount = Math.Round(Math.Max(0m, order.FinalAmount), 0, MidpointRounding.AwayFromZero);
        if (netAmount <= 0m)
            throw new BusinessException("INVALID_AMOUNT", "Đơn hàng có giá trị thuần bằng 0 nên không thể lập hóa đơn bán hàng gốc.");

        var vatTaxable = order.Details.Count == 0 || order.Details.Any(d => !d.IsDeleted && !d.IsGift && d.AppliedVatRate > 0m);
        var invoiceDate = request.InvoiceDate ?? HouseholdTaxService.ConvertToVietnamDate(order.OrderDate);
        var defaultSymbol = ResolveSymbolForYear(tenant?.DefaultInvoiceSymbol, invoiceDate.Year);
        var resolvedPaymentMethod = !string.IsNullOrWhiteSpace(request.PaymentMethod)
            ? request.PaymentMethod.Trim().ToUpperInvariant()
            : ResolvePaymentMethodForOrder(order.PaymentMethod, order.PaymentSplitsJson);
        if (string.IsNullOrWhiteSpace(resolvedPaymentMethod))
        {
            throw new BusinessException(
                "PAYMENT_METHOD_REQUIRED",
                "Đơn thanh toán kết hợp thiếu chi tiết chia tiền. Vui lòng chọn rõ hình thức thanh toán (TM, CK, TM/CK hoặc KHAC) trước khi lập hóa đơn điện tử.");
        }

        var invoice = new EInvoice
        {
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = order.BranchId,
            OrderId = order.Id,
            ReferenceCode = order.OrderCode,
            InvoiceSymbol = string.IsNullOrWhiteSpace(request.InvoiceSymbol) ? defaultSymbol : request.InvoiceSymbol.Trim().ToUpperInvariant(),
            InvoiceDate = invoiceDate,
            Nature = EInvoiceNature.Original,
            Amount = netAmount,
            VatTaxable = vatTaxable,
            PaymentMethod = resolvedPaymentMethod,
            BuyerType = request.BuyerType,
            BuyerName = request.BuyerType == EInvoiceBuyerType.Personal
                ? TrimOrNull(request.BuyerName) ?? "Khách lẻ không lấy hóa đơn"
                : TrimOrNull(request.BuyerName),
            BuyerLegalName = TrimOrNull(request.BuyerLegalName),
            BuyerTaxCode = TrimOrNull(request.BuyerTaxCode),
            BuyerNationalId = TrimOrNull(request.BuyerNationalId),
            BuyerAddress = TrimOrNull(request.BuyerAddress),
            BuyerEmail = TrimOrNull(request.BuyerEmail),
            BuyerPhone = TrimOrNull(request.BuyerPhone),
            BuyerCode = TrimOrNull(request.BuyerCode),
            SubmissionStatus = EInvoiceSubmissionStatus.Unsubmitted,
            CreatedBy = _tenantContext.CurrentUserId == Guid.Empty ? null : _tenantContext.CurrentUserId
        };

        await _repository.AddAsync(invoice, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return (await BuildInvoiceDtosAsync([invoice], cancellationToken))[0];
    }

    public async Task<EInvoiceDto> UpdateBuyerAsync(
        Guid id,
        UpdateEInvoiceBuyerRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        await TaxRequestValidation.EnsureValidAsync(new UpdateEInvoiceBuyerRequestValidator(), request, cancellationToken);
        var invoice = await _repository.GetByIdForUpdateAsync(id, cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy hóa đơn điện tử.");

        if (invoice.SubmissionStatus == EInvoiceSubmissionStatus.Submitted)
            throw new BusinessException("EINVOICE_ALREADY_SUBMITTED", "Hóa đơn điện tử đã nộp không thể chỉnh sửa; mọi sai sót phải lập hóa đơn điều chỉnh.");

        if (!string.IsNullOrWhiteSpace(request.InvoiceSymbol))
            invoice.InvoiceSymbol = request.InvoiceSymbol.Trim().ToUpperInvariant();
        if (request.InvoiceDate.HasValue && request.InvoiceDate.Value != invoice.InvoiceDate)
        {
            if (_lockGuard != null && invoice.Nature == EInvoiceNature.Adjusted)
            {
                await _lockGuard.ValidateTaxPeriodUnlockedAsync(
                    ToVietnamMidnightUtc(invoice.InvoiceDate),
                    "đổi ngày hóa đơn điều chỉnh",
                    cancellationToken);
                await _lockGuard.ValidateTaxPeriodUnlockedAsync(
                    ToVietnamMidnightUtc(request.InvoiceDate.Value),
                    "đổi ngày hóa đơn điều chỉnh",
                    cancellationToken);
            }
            invoice.InvoiceDate = request.InvoiceDate.Value;
        }
        if (!string.IsNullOrWhiteSpace(request.PaymentMethod))
            invoice.PaymentMethod = request.PaymentMethod.Trim().ToUpperInvariant();

        invoice.BuyerType = request.BuyerType;
        invoice.BuyerName = TrimOrNull(request.BuyerName);
        invoice.BuyerLegalName = TrimOrNull(request.BuyerLegalName);
        invoice.BuyerTaxCode = TrimOrNull(request.BuyerTaxCode);
        invoice.BuyerNationalId = TrimOrNull(request.BuyerNationalId);
        invoice.BuyerAddress = TrimOrNull(request.BuyerAddress);
        invoice.BuyerEmail = TrimOrNull(request.BuyerEmail);
        invoice.BuyerPhone = TrimOrNull(request.BuyerPhone);
        invoice.BuyerCode = TrimOrNull(request.BuyerCode);

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return (await BuildInvoiceDtosAsync([invoice], cancellationToken))[0];
    }

    public async Task<EInvoiceDto> CreateAdjustmentAsync(
        CreateAdjustmentEInvoiceRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        await TaxRequestValidation.EnsureValidAsync(new CreateAdjustmentEInvoiceRequestValidator(), request, cancellationToken);
        var origin = await _repository.GetByIdAsync(request.OriginalInvoiceId, cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy hóa đơn gốc để điều chỉnh.");

        // 1. Hóa đơn gốc phải ở trạng thái Đã nộp, chi nhánh đang hoạt động và kỳ gốc/điều chỉnh chưa khóa
        if (origin.SubmissionStatus != EInvoiceSubmissionStatus.Submitted)
            throw new BusinessException("INVALID_ORIGIN_INVOICE", "Chỉ được lập hóa đơn điều chỉnh cho hóa đơn gốc đã đánh dấu đã nộp.");
        if (origin.Nature != EInvoiceNature.Original)
            throw new BusinessException("INVALID_ORIGIN_INVOICE", "Vui lòng chọn trực tiếp hóa đơn gốc ban đầu để lập phiếu điều chỉnh.");
        if (request.InvoiceDate < origin.InvoiceDate)
            throw new BusinessException("INVALID_ADJUSTMENT_DATE", "Ngày lập hóa đơn điều chỉnh không được sớm hơn ngày phát hành hóa đơn gốc.");

        // Q1 + NĐ 70/2025: Cho phép lập hóa đơn điều chỉnh cho hóa đơn gốc lịch sử kể cả khi chi nhánh đã ngừng hoạt động (chỉ chặn chi nhánh bị xóa)
        var branch = await _repository.GetBranchAsync(origin.BranchId, cancellationToken)
            ?? throw new BusinessException("BRANCH_INVALID", "Không tìm thấy chi nhánh phát hành hóa đơn.");

        if (_lockGuard != null)
        {
            await _lockGuard.ValidateTaxPeriodUnlockedAsync(
                ToVietnamMidnightUtc(origin.InvoiceDate),
                "lập hóa đơn điều chỉnh về kỳ gốc",
                cancellationToken);
            await _lockGuard.ValidateTaxPeriodUnlockedAsync(
                ToVietnamMidnightUtc(request.InvoiceDate),
                "lập hóa đơn điều chỉnh",
                cancellationToken);
        }

        // 2. Tính số tiền chuẩn: điều chỉnh thông tin bắt buộc bằng 0; tăng/giảm phải nguyên dương > 0 và không giảm âm hóa đơn gốc
        var normalizedAmount = request.AdjustmentType == EInvoiceAdjustmentType.Info
            ? 0m
            : Math.Round(request.Amount, 0, MidpointRounding.AwayFromZero);
        if (request.AdjustmentType != EInvoiceAdjustmentType.Info && normalizedAmount <= 0m)
            throw new BusinessException("INVALID_AMOUNT", "Số tiền điều chỉnh tăng hoặc giảm phải lớn hơn 0 đồng.");

        if (request.AdjustmentType == EInvoiceAdjustmentType.Decrease)
        {
            var (sumIncrease, sumDecrease) = await _repository.GetAdjustmentTotalsAsync(origin.TenantId, origin.Id, cancellationToken);
            var remainingNet = origin.Amount + sumIncrease - sumDecrease;
            if (normalizedAmount > remainingNet)
            {
                throw new BusinessException(
                    "ADJUSTMENT_EXCEEDS_ORIGIN",
                    $"Số tiền điều chỉnh giảm ({normalizedAmount:N0} đ) vượt quá giá trị thuần còn lại của hóa đơn gốc ({remainingNet:N0} đ).");
            }
        }

        // 3. Sinh mã tham chiếu tuần tự -DC1, -DC2 dựa theo MAX hậu tố gồm cả bản nháp đã xóa mềm (chống trùng 409 vĩnh viễn)
        var nextSequence = await _repository.GetNextAdjustmentSequenceAsync(origin.TenantId, origin.Id, cancellationToken);
        var referenceCode = $"{origin.ReferenceCode}-DC{nextSequence}";

        var tenant = await _taxRepository.GetCurrentTenantAsync(cancellationToken);
        var symbol = ResolveSymbolForYear(tenant?.DefaultInvoiceSymbol, request.InvoiceDate.Year);

        var adjustment = new EInvoice
        {
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = origin.BranchId,
            OrderId = origin.OrderId,
            OriginalInvoiceId = origin.Id,
            ReferenceCode = referenceCode,
            InvoiceSymbol = symbol,
            InvoiceDate = request.InvoiceDate,
            Nature = EInvoiceNature.Adjusted,
            AdjustmentType = request.AdjustmentType,
            Amount = normalizedAmount,
            VatTaxable = request.VatTaxable,
            PaymentMethod = !string.IsNullOrWhiteSpace(request.PaymentMethod)
                ? request.PaymentMethod.Trim().ToUpperInvariant()
                : origin.PaymentMethod,
            BuyerType = request.BuyerType ?? origin.BuyerType,
            BuyerName = ResolveAdjustmentField(request.BuyerName, origin.BuyerName),
            BuyerLegalName = ResolveAdjustmentField(request.BuyerLegalName, origin.BuyerLegalName),
            BuyerTaxCode = ResolveAdjustmentField(request.BuyerTaxCode, origin.BuyerTaxCode),
            BuyerNationalId = ResolveAdjustmentField(request.BuyerNationalId, origin.BuyerNationalId),
            BuyerAddress = ResolveAdjustmentField(request.BuyerAddress, origin.BuyerAddress),
            BuyerEmail = ResolveAdjustmentField(request.BuyerEmail, origin.BuyerEmail),
            BuyerPhone = ResolveAdjustmentField(request.BuyerPhone, origin.BuyerPhone),
            BuyerCode = ResolveAdjustmentField(request.BuyerCode, origin.BuyerCode),
            AdjustmentReason = request.AdjustmentReason.Trim(),
            SubmissionStatus = EInvoiceSubmissionStatus.Unsubmitted,
            CreatedBy = _tenantContext.CurrentUserId == Guid.Empty ? null : _tenantContext.CurrentUserId
        };

        await _repository.AddAsync(adjustment, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return (await BuildInvoiceDtosAsync([adjustment], cancellationToken))[0];
    }

    public async Task<IReadOnlyList<EInvoiceDto>> MarkSubmittedAsync(
        MarkEInvoicesSubmittedRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        await TaxRequestValidation.EnsureValidAsync(new MarkEInvoicesSubmittedRequestValidator(), request, cancellationToken);

        var numberById = new Dictionary<Guid, string?>(request.Items.Count);
        foreach (var item in request.Items)
        {
            numberById[item.Id] = TrimOrNull(item.InvoiceNumber);
        }

        var ids = request.Items.Select(x => x.Id).Distinct().ToList();
        var invoices = await _repository.GetByIdsForUpdateAsync(ids, cancellationToken);
        if (invoices.Count != ids.Count)
            throw new NotFoundException("Có hóa đơn không tồn tại trong hệ thống để xác nhận đã nộp.");

        // 1. Chặn nộp trên chi nhánh đã ngừng hoạt động và kiểm tra chuẩn SePay + trùng số hóa đơn
        var pendingInvoices = invoices.Where(x => x.SubmissionStatus != EInvoiceSubmissionStatus.Submitted).ToList();
        if (pendingInvoices.Count > 0)
        {
            var pendingBranchIds = pendingInvoices.Select(x => x.BranchId).Distinct().ToList();
            var branches = await _repository.GetBranchesMapAsync(pendingBranchIds, cancellationToken);
            if (pendingInvoices.Any(x => !branches.TryGetValue(x.BranchId, out var b) ||
                                         (!b.IsActive && x.Nature != EInvoiceNature.Adjusted)))
            {
                throw new BusinessException("BRANCH_INACTIVE", "Chi nhánh đã ngừng hoạt động nên không thể xác nhận nộp hóa đơn điện tử.");
            }

            // Kiểm tra khóa kỳ thuế & trần giảm trừ lũy kế tại thời điểm xác nhận nộp cho hóa đơn điều chỉnh
            var pendingAdjustments = pendingInvoices.Where(x => x.Nature == EInvoiceNature.Adjusted).ToList();
            if (pendingAdjustments.Count > 0)
            {
                var originIds = pendingAdjustments
                    .Where(x => x.OriginalInvoiceId.HasValue)
                    .Select(x => x.OriginalInvoiceId!.Value)
                    .Distinct()
                    .ToList();
                var originsById = new Dictionary<Guid, EInvoice>();
                foreach (var oid in originIds)
                {
                    var orig = await _repository.GetByIdAsync(oid, cancellationToken);
                    if (orig != null) originsById[oid] = orig;
                }

                foreach (var adj in pendingAdjustments)
                {
                    originsById.TryGetValue(adj.OriginalInvoiceId ?? Guid.Empty, out var orig);
                    if (_lockGuard != null)
                    {
                        if (orig != null)
                        {
                            await _lockGuard.ValidateTaxPeriodUnlockedAsync(
                                ToVietnamMidnightUtc(orig.InvoiceDate),
                                "xác nhận nộp hóa đơn điều chỉnh về kỳ gốc",
                                cancellationToken);
                        }
                        await _lockGuard.ValidateTaxPeriodUnlockedAsync(
                            ToVietnamMidnightUtc(adj.InvoiceDate),
                            "xác nhận nộp hóa đơn điều chỉnh",
                            cancellationToken);
                    }

                    if (adj.AdjustmentType == EInvoiceAdjustmentType.Decrease && orig != null)
                    {
                        var (sumSubmittedIncrease, sumDecreaseAll) = await _repository.GetAdjustmentTotalsAsync(orig.TenantId, orig.Id, cancellationToken);
                        var otherDecreases = Math.Max(0m, sumDecreaseAll - adj.Amount);
                        var remainingNet = orig.Amount + sumSubmittedIncrease - otherDecreases;
                        if (adj.Amount > remainingNet)
                        {
                            throw new BusinessException(
                                "ADJUSTMENT_EXCEEDS_ORIGIN",
                                $"Số tiền điều chỉnh giảm ({adj.Amount:N0} đ) vượt quá giá trị thuần còn lại của hóa đơn gốc ({remainingNet:N0} đ).");
                        }
                    }
                }
            }

            var checkedDtos = await BuildInvoiceDtosAsync(pendingInvoices, cancellationToken);
            var invalid = checkedDtos.Where(d => !d.IsValidForSePay).ToList();
            if (invalid.Count > 0)
            {
                var detail = string.Join(" | ", invalid.Take(3).Select(x => $"{x.ReferenceCode}: {string.Join("; ", x.ValidationErrors)}"));
                throw new BusinessException(
                    "EINVOICE_VALIDATION_FAILED",
                    $"Có {invalid.Count} hóa đơn chưa đạt chuẩn kiểm duyệt nên chưa thể đánh dấu đã nộp: {detail}");
            }

            var seenBatchNumbers = new HashSet<(string TenantId, string Symbol, string Number)>();
            foreach (var invoice in pendingInvoices)
            {
                var effectiveNumber = numberById.TryGetValue(invoice.Id, out var num) && !string.IsNullOrWhiteSpace(num)
                    ? num
                    : TrimOrNull(invoice.InvoiceNumber);
                if (string.IsNullOrWhiteSpace(effectiveNumber)) continue;

                var key = (invoice.TenantId, invoice.InvoiceSymbol, effectiveNumber);
                if (!seenBatchNumbers.Add(key) ||
                    await _repository.ExistsInvoiceNumberAsync(invoice.TenantId, invoice.InvoiceSymbol, effectiveNumber, invoice.Id, cancellationToken))
                {
                    throw new BusinessException(
                        "DUPLICATE_KEY",
                        $"Số hóa đơn {effectiveNumber} (ký hiệu {invoice.InvoiceSymbol}) đã tồn tại trong cửa hàng.");
                }
            }
        }

        var nowUtc = DateTime.UtcNow;
        foreach (var invoice in pendingInvoices)
        {
            invoice.SubmissionStatus = EInvoiceSubmissionStatus.Submitted;
            invoice.SubmittedAtUtc = nowUtc;
            if (numberById.TryGetValue(invoice.Id, out var number) && !string.IsNullOrWhiteSpace(number))
            {
                invoice.InvoiceNumber = number;
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return await BuildInvoiceDtosAsync(invoices, cancellationToken);
    }

    public async Task<SePayExportBundleDto> ExportSePayJsonBundleAsync(
        ExportEInvoicesRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        var (invoices, dtos) = await LoadAndValidateForExportAsync(request, cancellationToken);

        // 1. Batch load chi tiết mặt hàng và chi nhánh 1 lần duy nhất cho mọi hóa đơn (loại bỏ N+1 query)
        var originalOrderIds = invoices
            .Where(i => i.Nature == EInvoiceNature.Original && i.OrderId.HasValue)
            .Select(i => i.OrderId!.Value)
            .Distinct()
            .ToList();
        var branchIds = invoices.Select(i => i.BranchId).Distinct().ToList();
        var orderDetailsMap = await _repository.GetOrderDetailsByOrderIdsMapAsync(originalOrderIds, cancellationToken);
        var branchesMap = await _repository.GetBranchesMapAsync(branchIds, cancellationToken);
        var originRefById = dtos.ToDictionary(d => d.Id, d => d.OriginalReferenceCode);

        // 2. Dựng JSON đúng cấu trúc SePay eInvoice Sandbox API v1 (/v1/invoices/create và /v1/invoices/adjust)
        var createPayloads = new List<object>();
        var adjustPayloads = new List<object>();

        foreach (var invoice in invoices)
        {
            orderDetailsMap.TryGetValue(invoice.OrderId ?? Guid.Empty, out var details);
            branchesMap.TryGetValue(invoice.BranchId, out var branch);
            var sellerStoreXid = branch?.BranchCode ?? string.Empty;
            var items = BuildInvoiceItemsFromDetails(invoice, details);
            var buyerPayload = BuildSePayBuyerObject(invoice);
            var isDecrease = invoice.Nature == EInvoiceNature.Adjusted && invoice.AdjustmentType == EInvoiceAdjustmentType.Decrease;
            var sign = isDecrease ? -1m : 1m;
            var itemPayloads = items.Select(it => new
            {
                line_number = it.LineNumber,
                line_type = it.LineType,
                item_code = it.ItemCode,
                item_name = it.ItemName,
                unit = it.UnitName,
                quantity = it.Quantity,
                unit_price = it.UnitPrice * sign,
                discount_amount = it.DiscountAmount,
                total_amount = (long)Math.Round(it.LineTotal * sign, 0, MidpointRounding.AwayFromZero)
            }).ToList();

            if (invoice.Nature == EInvoiceNature.Original)
            {
                createPayloads.Add(new
                {
                    reference_code = invoice.ReferenceCode,
                    template_code = "2",
                    invoice_series = invoice.InvoiceSymbol,
                    issued_date = $"{invoice.InvoiceDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)} 00:00:00",
                    seller_store_xid = sellerStoreXid,
                    currency = "VND",
                    payment_method = invoice.PaymentMethod,
                    is_draft = false,
                    buyer = buyerPayload,
                    items = itemPayloads,
                    total_amount = (long)Math.Round(invoice.Amount, 0, MidpointRounding.AwayFromZero)
                });
            }
            else
            {
                var adjType = invoice.AdjustmentType switch
                {
                    EInvoiceAdjustmentType.Increase => "increase",
                    EInvoiceAdjustmentType.Decrease => "decrease",
                    _ => "info"
                };

                originRefById.TryGetValue(invoice.Id, out var originRef);
                adjustPayloads.Add(new
                {
                    reference_code = invoice.ReferenceCode,
                    original_invoice_reference_code = originRef ?? string.Empty,
                    template_code = "2",
                    invoice_series = invoice.InvoiceSymbol,
                    issued_date = $"{invoice.InvoiceDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)} 00:00:00",
                    seller_store_xid = sellerStoreXid,
                    currency = "VND",
                    payment_method = invoice.PaymentMethod,
                    is_draft = false,
                    adjustment_type = adjType,
                    adjustment_reason = invoice.AdjustmentReason ?? string.Empty,
                    buyer = buyerPayload,
                    items = itemPayloads,
                    total_amount = (long)Math.Round(invoice.Amount * sign, 0, MidpointRounding.AwayFromZero)
                });
            }
        }

        return new SePayExportBundleDto(DateTime.UtcNow, invoices.Count, createPayloads, adjustPayloads);
    }

    public async Task<IReadOnlyList<EInvoiceDetailDto>> GetValidatedDetailsForExportAsync(
        ExportEInvoicesRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        var (invoices, dtos) = await LoadAndValidateForExportAsync(request, cancellationToken);

        var originalOrderIds = invoices
            .Where(i => i.Nature == EInvoiceNature.Original && i.OrderId.HasValue)
            .Select(i => i.OrderId!.Value)
            .Distinct()
            .ToList();
        var orderDetailsMap = await _repository.GetOrderDetailsByOrderIdsMapAsync(originalOrderIds, cancellationToken);
        var dtoById = dtos.ToDictionary(d => d.Id);

        var result = new List<EInvoiceDetailDto>(invoices.Count);
        foreach (var invoice in invoices)
        {
            orderDetailsMap.TryGetValue(invoice.OrderId ?? Guid.Empty, out var details);
            var items = BuildInvoiceItemsFromDetails(invoice, details);
            result.Add(new EInvoiceDetailDto(dtoById[invoice.Id], items));
        }

        return result;
    }

    private async Task<(IReadOnlyList<EInvoice> Invoices, IReadOnlyList<EInvoiceDto> Dtos)> LoadAndValidateForExportAsync(
        ExportEInvoicesRequest request,
        CancellationToken cancellationToken)
    {
        if (request.InvoiceIds is not { Count: > 0 })
            ValidateDateFilters(request.Year, request.Quarter, request.FromDate, request.ToDate);
        ValidateFilterEnums(request.SubmissionStatus, request.Nature);

        var invoices = await _repository.GetListForExportAsync(request, cancellationToken);
        if (invoices.Count == 0)
            throw new BusinessException("NO_EINVOICES_TO_EXPORT", "Không có hóa đơn điện tử nào phù hợp điều kiện xuất tệp.");

        var dtos = await BuildInvoiceDtosAsync(invoices, cancellationToken);
        var invalidList = dtos.Where(d => !d.IsValidForSePay).ToList();
        if (invalidList.Count > 0)
        {
            var detail = string.Join(" | ", invalidList.Take(3).Select(x => $"{x.ReferenceCode}: {string.Join("; ", x.ValidationErrors)}"));
            throw new BusinessException(
                "EINVOICE_VALIDATION_FAILED",
                $"Có {invalidList.Count} hóa đơn chưa đạt chuẩn kiểm duyệt để xuất tệp nộp. Vui lòng sửa trước: {detail}");
        }

        return (invoices, dtos);
    }

    public async Task DeleteDraftAsync(Guid id, CancellationToken cancellationToken = default)
    {
        RequireOwner();
        var invoice = await _repository.GetByIdForUpdateAsync(id, cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy hóa đơn điện tử.");

        if (invoice.SubmissionStatus == EInvoiceSubmissionStatus.Submitted)
            throw new BusinessException("EINVOICE_ALREADY_SUBMITTED", "Hóa đơn đã nộp không thể xóa; vui lòng lập hóa đơn điều chỉnh nếu có sai sót.");

        invoice.IsDeleted = true;
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<EInvoiceDto>> BuildInvoiceDtosAsync(
        IReadOnlyList<EInvoice> invoices,
        CancellationToken cancellationToken)
    {
        if (invoices.Count == 0) return Array.Empty<EInvoiceDto>();

        var tenant = await _taxRepository.GetCurrentTenantAsync(cancellationToken);
        var branchIds = invoices.Select(i => i.BranchId).Distinct().ToList();
        var orderIds = invoices.Where(i => i.OrderId.HasValue).Select(i => i.OrderId!.Value).Distinct().ToList();
        var originIds = invoices.Where(i => i.OriginalInvoiceId.HasValue).Select(i => i.OriginalInvoiceId!.Value).Distinct().ToList();

        var branches = await _repository.GetBranchesMapAsync(branchIds, cancellationToken);
        var orderCodes = await _repository.GetOrderCodesMapAsync(orderIds, cancellationToken);
        var originInvoices = await _repository.GetByIdsAsNoTrackingMapAsync(originIds, cancellationToken);

        var result = new List<EInvoiceDto>(invoices.Count);
        foreach (var invoice in invoices)
        {
            branches.TryGetValue(invoice.BranchId, out var branch);
            string? orderCode = invoice.OrderId.HasValue && orderCodes.TryGetValue(invoice.OrderId.Value, out var oc) ? oc : null;
            EInvoice? originInvoice = invoice.OriginalInvoiceId.HasValue && originInvoices.TryGetValue(invoice.OriginalInvoiceId.Value, out var oi) ? oi : null;

            var errors = ValidateForSePay(invoice, tenant, branch, originInvoice);
            result.Add(TaxEInvoiceMapper.ToDto(invoice, branch?.Name, orderCode, originInvoice?.ReferenceCode, errors));
        }

        return result;
    }

    internal static IReadOnlyList<string> ValidateForSePay(
        EInvoice invoice,
        Tenant? tenant,
        Branch? branch,
        EInvoice? originInvoice)
    {
        var errors = new List<string>();

        // 1. Ký hiệu hóa đơn mẫu 2 phải khớp 2 chữ số năm phát hành (VD: 2C26MMT cho năm 2026)
        var symbolMatch = InvoiceSymbolRegex.Match(invoice.InvoiceSymbol ?? string.Empty);
        if (!symbolMatch.Success)
        {
            errors.Add("Ký hiệu hóa đơn không đúng định dạng hóa đơn bán hàng (ví dụ: 2C26MMT).");
        }
        else
        {
            var expectedYy = (invoice.InvoiceDate.Year % 100).ToString("D2");
            if (symbolMatch.Groups[1].Value != expectedYy)
            {
                errors.Add($"Hai chữ số năm trong ký hiệu hóa đơn phải khớp năm phát hành {invoice.InvoiceDate.Year}.");
            }
        }

        // 2. Ngày hóa đơn không được trước ngày cơ quan thuế chấp nhận tờ khai đăng ký
        if (tenant?.TaxApprovedDate != null && invoice.InvoiceDate < tenant.TaxApprovedDate.Value)
        {
            errors.Add($"Ngày lập hóa đơn ({invoice.InvoiceDate:dd/MM/yyyy}) sớm hơn ngày cơ quan thuế chấp nhận sử dụng ({tenant.TaxApprovedDate.Value:dd/MM/yyyy}).");
        }

        // 3. Chi nhánh phát hành phải hợp lệ (giữ lịch sử cho phép xem/xuất HĐĐT đã nộp nếu chi nhánh đã đóng)
        if (branch == null)
        {
            errors.Add("Chi nhánh phát hành không hợp lệ hoặc đã bị xóa.");
        }
        else if (!branch.IsActive &&
                 invoice.SubmissionStatus != EInvoiceSubmissionStatus.Submitted &&
                 invoice.Nature != EInvoiceNature.Adjusted)
        {
            errors.Add("Chi nhánh phát hành đã ngừng hoạt động.");
        }

        // 4. Hình thức thanh toán hợp lệ
        if (!ValidPaymentMethods.Contains(invoice.PaymentMethod ?? string.Empty))
        {
            errors.Add("Hình thức thanh toán chỉ chấp nhận Tiền mặt, Chuyển khoản, Tiền mặt và Chuyển khoản hoặc Khác.");
        }

        // 5. Thông tin người mua
        if (invoice.BuyerType == EInvoiceBuyerType.Company)
        {
            if (string.IsNullOrWhiteSpace(invoice.BuyerLegalName) && string.IsNullOrWhiteSpace(invoice.BuyerName))
                errors.Add("Hóa đơn xuất cho công ty hoặc tổ chức bắt buộc có tên đơn vị.");
            if (string.IsNullOrWhiteSpace(invoice.BuyerTaxCode) || !TaxCodeRegex.IsMatch(invoice.BuyerTaxCode.Trim()))
                errors.Add("Mã số thuế bên mua phải gồm đúng 10 hoặc 13 chữ số.");
            if (string.IsNullOrWhiteSpace(invoice.BuyerAddress))
                errors.Add("Hóa đơn xuất cho công ty hoặc tổ chức bắt buộc có địa chỉ.");
        }
        else if (!string.IsNullOrWhiteSpace(invoice.BuyerNationalId) && !CccdRegex.IsMatch(invoice.BuyerNationalId.Trim()))
        {
            errors.Add("Số căn cước công dân của người mua phải gồm đúng 12 chữ số.");
        }

        // 6. Số tiền là số nguyên VND
        if (invoice.Amount != Math.Truncate(invoice.Amount))
        {
            errors.Add("Tổng tiền hóa đơn bằng đồng Việt Nam phải là số nguyên.");
        }

        // 7. Điều kiện riêng theo tính chất Gốc vs Điều chỉnh
        if (invoice.Nature == EInvoiceNature.Original)
        {
            if (invoice.Amount <= 0m)
                errors.Add("Hóa đơn gốc bắt buộc có tổng tiền lớn hơn 0 đồng.");
        }
        else
        {
            if (originInvoice == null || originInvoice.SubmissionStatus != EInvoiceSubmissionStatus.Submitted)
                errors.Add("Hóa đơn điều chỉnh phải tham chiếu tới hóa đơn gốc đã đánh dấu đã nộp.");
            if (originInvoice != null && invoice.InvoiceDate < originInvoice.InvoiceDate)
                errors.Add($"Ngày lập hóa đơn điều chỉnh ({invoice.InvoiceDate:dd/MM/yyyy}) không được sớm hơn ngày hóa đơn gốc ({originInvoice.InvoiceDate:dd/MM/yyyy}).");
            if (string.IsNullOrWhiteSpace(invoice.AdjustmentReason))
                errors.Add("Hóa đơn điều chỉnh bắt buộc có lý do điều chỉnh.");
            if (invoice.AdjustmentType == EInvoiceAdjustmentType.Info && invoice.Amount != 0m)
                errors.Add("Hóa đơn điều chỉnh thông tin bắt buộc có tổng tiền bằng 0 đồng.");
            if (invoice.AdjustmentType is EInvoiceAdjustmentType.Increase or EInvoiceAdjustmentType.Decrease && invoice.Amount <= 0m)
                errors.Add("Hóa đơn điều chỉnh tăng hoặc giảm phải có số tiền lớn hơn 0 đồng.");
        }

        return errors;
    }

    /// <summary>
    /// Xác định mã hình thức thanh toán HĐĐT theo tiền thực thu từ PaymentSplitsJson và PaymentMethod:
    /// - Nợ toàn bộ (DEBT/CREDIT/REDUCE_DEBT hoặc chỉ có split CREDIT) -> KHAC
    /// - Tiền mặt (+ nợ nếu có) -> TM; Chuyển khoản (+ nợ nếu có) -> CK; Cả hai (+ nợ nếu có) -> TM/CK
    /// - Đơn cũ ghi MIXED nhưng thiếu PaymentSplitsJson -> trả null để yêu cầu xác nhận tường minh thay vì tự điền TM.
    /// </summary>
    public static string? ResolvePaymentMethodForOrder(string? paymentMethod, string? paymentSplitsJson)
    {
        var splits = OrderPaymentSplitHelper.ParseSplits(paymentSplitsJson);
        if (splits.Count > 0)
        {
            var hasCash = splits.Any(s => s.Method == "CASH" && s.Amount > 0m);
            var hasBank = splits.Any(s => s.Method == "BANK" && s.Amount > 0m);
            var hasCredit = splits.Any(s => s.Method == "CREDIT" && s.Amount > 0m);

            if (hasCash && hasBank) return "TM/CK";
            if (hasCash) return "TM";
            if (hasBank) return "CK";
            if (hasCredit) return "KHAC";
        }

        var value = (paymentMethod ?? string.Empty).Trim().ToUpperInvariant();
        return value switch
        {
            "TM" or "CASH" or "TIENMAT" => "TM",
            "CK" or "BANK" or "BANK_TRANSFER" or "TRANSFER" or "QR" or "VIETQR" or "SEPAY" => "CK",
            "TM/CK" => "TM/CK",
            "MIXED" => null,
            "DEBT" or "CREDIT" or "REDUCE_DEBT" or "KHAC" or "OTHER" => "KHAC",
            "" => null,
            _ => "KHAC"
        };
    }

    public static string NormalizePaymentMethod(string? raw)
    {
        var value = (raw ?? string.Empty).Trim().ToUpperInvariant();
        return value switch
        {
            "TM" or "CASH" or "TIENMAT" => "TM",
            "CK" or "BANK" or "BANK_TRANSFER" or "TRANSFER" or "QR" or "VIETQR" or "SEPAY" => "CK",
            "TM/CK" or "MIXED" => "TM/CK",
            "DEBT" or "CREDIT" or "REDUCE_DEBT" or "KHAC" or "OTHER" => "KHAC",
            _ => "KHAC"
        };
    }

    private static IReadOnlyList<EInvoiceItemDto> BuildInvoiceItemsFromDetails(
        EInvoice invoice,
        IReadOnlyList<OrderDetail>? details)
    {
        var activeDetails = details?.Where(d => !d.IsDeleted).ToList();
        if (invoice.Nature == EInvoiceNature.Original && activeDetails is { Count: > 0 })
        {
            var items = new List<EInvoiceItemDto>(activeDetails.Count);
            var rawWeights = new List<decimal>(activeDetails.Count);
            var nonGiftIndices = new List<int>(activeDetails.Count);

            for (var idx = 0; idx < activeDetails.Count; idx++)
            {
                var d = activeDetails[idx];
                if (d.IsGift)
                {
                    items.Add(new EInvoiceItemDto(
                        LineNumber: d.LineNumber > 0 ? d.LineNumber : idx + 1,
                        ItemCode: d.Product?.ProductCode ?? $"SP-{idx + 1:D2}",
                        ItemName: d.Product?.Name ?? "Hàng hóa bán lẻ",
                        UnitName: string.IsNullOrWhiteSpace(d.UnitName) ? "Cái" : d.UnitName!,
                        Quantity: d.Qty,
                        UnitPrice: 0m,
                        DiscountAmount: 0m,
                        LineTotal: 0m,
                        LineType: 2));
                    rawWeights.Add(0m);
                    continue;
                }

                var rawLineTotal = Math.Max(0m, d.ActualPrice * d.Qty);
                var lineTotal = Math.Round(rawLineTotal, 0, MidpointRounding.AwayFromZero);
                var unitPrice = d.Qty > 0m
                    ? Math.Round(lineTotal / d.Qty, 2, MidpointRounding.AwayFromZero)
                    : 0m;

                nonGiftIndices.Add(items.Count);
                rawWeights.Add(rawLineTotal);
                items.Add(new EInvoiceItemDto(
                    LineNumber: d.LineNumber > 0 ? d.LineNumber : idx + 1,
                    ItemCode: d.Product?.ProductCode ?? $"SP-{idx + 1:D2}",
                    ItemName: d.Product?.Name ?? "Hàng hóa bán lẻ",
                    UnitName: string.IsNullOrWhiteSpace(d.UnitName) ? "Cái" : d.UnitName!,
                    Quantity: d.Qty,
                    UnitPrice: unitPrice,
                    DiscountAmount: 0m,
                    LineTotal: lineTotal,
                    LineType: 1));
            }

            var targetTotal = Math.Round(Math.Max(0m, invoice.Amount), 0, MidpointRounding.AwayFromZero);
            var currentSum = items.Where(x => x.LineType == 1).Sum(x => x.LineTotal);
            if (currentSum != targetTotal)
            {
                if (nonGiftIndices.Count > 0)
                {
                    // Phân bổ theo phương pháp phần dư lớn nhất (Largest Remainder / Hamilton) trên các dòng LineType == 1:
                    // bảo toàn chính xác sum(LineTotal) == targetTotal, mọi dòng >= 0, giữ nguyên dòng quà tặng (LineType == 2) bằng 0.
                    var totalWeight = nonGiftIndices.Sum(i => rawWeights[i]);
                    var useEqualWeights = totalWeight <= 0m;
                    var denominator = useEqualWeights ? nonGiftIndices.Count : totalWeight;

                    var allocations = new (int Index, decimal FloorValue, decimal Remainder, decimal Weight)[nonGiftIndices.Count];
                    decimal floorSum = 0m;
                    for (var k = 0; k < nonGiftIndices.Count; k++)
                    {
                        var idx = nonGiftIndices[k];
                        var weight = useEqualWeights ? 1m : rawWeights[idx];
                        var exactShare = weight * targetTotal / denominator;
                        var floored = Math.Floor(exactShare);
                        floorSum += floored;
                        allocations[k] = (idx, floored, exactShare - floored, weight);
                    }

                    var leftover = (long)(targetTotal - floorSum);
                    var orderedByRemainder = allocations
                        .OrderByDescending(a => a.Remainder)
                        .ThenByDescending(a => a.Weight)
                        .ThenBy(a => a.Index)
                        .ToList();

                    var finalLineTotals = new Dictionary<int, decimal>(nonGiftIndices.Count);
                    for (var k = 0; k < orderedByRemainder.Count; k++)
                    {
                        var bonus = k < leftover ? 1m : 0m;
                        finalLineTotals[orderedByRemainder[k].Index] = orderedByRemainder[k].FloorValue + bonus;
                    }

                    foreach (var idx in nonGiftIndices)
                    {
                        var it = items[idx];
                        var finalTotal = finalLineTotals[idx];
                        var adjustedUnitPrice = it.Quantity > 0m
                            ? Math.Round(finalTotal / it.Quantity, 2, MidpointRounding.AwayFromZero)
                            : 0m;
                        items[idx] = it with
                        {
                            LineTotal = finalTotal,
                            UnitPrice = adjustedUnitPrice
                        };
                    }
                }
                else if (targetTotal > 0m)
                {
                    // Trường hợp đặc biệt toàn bộ chi tiết là quà tặng nhưng tổng chứng từ > 0: thêm 1 dòng tổng hợp để khớp đầu hóa đơn
                    items.Insert(0, new EInvoiceItemDto(
                        LineNumber: 1,
                        ItemCode: "HH-01",
                        ItemName: "Hàng hóa bán lẻ tổng hợp",
                        UnitName: "Lần",
                        Quantity: 1m,
                        UnitPrice: targetTotal,
                        DiscountAmount: 0m,
                        LineTotal: targetTotal,
                        LineType: 1));
                    for (var i = 0; i < items.Count; i++)
                    {
                        items[i] = items[i] with { LineNumber = i + 1 };
                    }
                }
            }

            return items;
        }

        // Hóa đơn điều chỉnh hoặc hóa đơn tổng hợp không có OrderDetails -> 1 dòng chuẩn
        var lineType = invoice.Nature == EInvoiceNature.Adjusted && invoice.AdjustmentType == EInvoiceAdjustmentType.Info ? 4 : 1;
        var itemName = !string.IsNullOrWhiteSpace(invoice.AdjustmentReason)
            ? invoice.AdjustmentReason!
            : "Hàng hóa bán lẻ tổng hợp";

        return
        [
            new EInvoiceItemDto(
                LineNumber: 1,
                ItemCode: invoice.Nature == EInvoiceNature.Adjusted ? "DC-01" : "HH-01",
                ItemName: itemName,
                UnitName: "Lần",
                Quantity: lineType == 4 ? 0m : 1m,
                UnitPrice: invoice.Amount,
                DiscountAmount: 0m,
                LineTotal: invoice.Amount,
                LineType: lineType)
        ];
    }

    private static string ResolveSymbolForYear(string? tenantDefaultSymbol, int year)
    {
        var yearSuffix = (year % 100).ToString("D2");
        return string.IsNullOrWhiteSpace(tenantDefaultSymbol)
            ? $"2C{yearSuffix}MMT"
            : Regex.Replace(tenantDefaultSymbol.Trim().ToUpperInvariant(), @"^2C\d{2}", $"2C{yearSuffix}");
    }

    private static void ValidateFilterEnums(EInvoiceSubmissionStatus? status, EInvoiceNature? nature)
    {
        if (status.HasValue && !Enum.IsDefined(status.Value))
            throw new BusinessException("INVALID_FILTER", "Tham số lọc trạng thái nộp hóa đơn không hợp lệ.");
        if (nature.HasValue && !Enum.IsDefined(nature.Value))
            throw new BusinessException("INVALID_FILTER", "Tham số lọc tính chất hóa đơn không hợp lệ.");
    }

    private static void ValidateDateFilters(int? year, int? quarter, DateOnly? fromDate, DateOnly? toDate)
    {
        if (year is < 2020 or > 2100)
            throw new BusinessException("INVALID_TAX_PERIOD", "Năm tra cứu hóa đơn phải nằm trong khoảng từ 2020 đến 2100.");
        if (quarter is < 1 or > 4)
            throw new BusinessException("INVALID_TAX_PERIOD", "Quý tra cứu hóa đơn phải nằm trong khoảng từ 1 đến 4.");
        if (quarter.HasValue && !year.HasValue)
            throw new BusinessException("INVALID_TAX_PERIOD", "Vui lòng chọn năm khi lọc hóa đơn theo quý.");
        if (fromDate.HasValue && toDate.HasValue && fromDate.Value > toDate.Value)
            throw new BusinessException("INVALID_DATE_RANGE", "Từ ngày không được lớn hơn đến ngày.");
    }

    private static object BuildSePayBuyerObject(EInvoice invoice) => new
    {
        type = invoice.BuyerType == EInvoiceBuyerType.Company ? "company" : "personal",
        name = invoice.BuyerName ?? string.Empty,
        legal_name = invoice.BuyerLegalName ?? invoice.BuyerName ?? string.Empty,
        tax_code = invoice.BuyerTaxCode ?? string.Empty,
        national_id = invoice.BuyerNationalId ?? string.Empty,
        address = invoice.BuyerAddress ?? string.Empty,
        email = invoice.BuyerEmail ?? string.Empty,
        phone = invoice.BuyerPhone ?? string.Empty,
        buyer_code = invoice.BuyerCode ?? string.Empty
    };

    private static DateTime ToVietnamMidnightUtc(DateOnly date)
    {
        var vnMidnight = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(vnMidnight, HouseholdTaxService.GetVietnamTimeZone());
    }

    private static string? ResolveAdjustmentField(string? requested, string? originValue)
        => requested is not null ? TrimOrNull(requested) : originValue;

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void RequireOwner() => TenantRoleGuard.RequireStoreOwner(_tenantContext, "hóa đơn điện tử");
}
