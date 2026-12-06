using System.Text.RegularExpressions;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Tax.Dtos;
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
    private static readonly Regex InvoiceNumberRegex = new(@"^\d{1,8}$", RegexOptions.Compiled);
    private static readonly Regex TaxCodeRegex = new(@"^(\d{10}(-\d{3})?|\d{13})$", RegexOptions.Compiled);
    private static readonly Regex CccdRegex = new(@"^\d{12}$", RegexOptions.Compiled);
    private static readonly HashSet<string> ValidPaymentMethods = ["TM", "CK", "TM/CK", "KHAC"];

    private readonly IEInvoiceRepository _repository;
    private readonly IHouseholdTaxRepository _taxRepository;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;

    public EInvoiceService(
        IEInvoiceRepository repository,
        IHouseholdTaxRepository taxRepository,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _taxRepository = taxRepository;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
    }

    public async Task<PagedResult<EInvoiceDto>> GetPageAsync(
        EInvoiceQuery query,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        ValidateDateFilters(query.Year, query.Quarter, query.FromDate, query.ToDate);

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);

        if (query.OnlyInvalid)
        {
            // Tải theo từng lô 200 bản ghi để kiểm duyệt đầy đủ không bỏ sót hóa đơn lỗi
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

            return new PagedResult<EInvoiceDto>
            {
                Items = allInvalid.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
                Page = page,
                PageSize = pageSize,
                TotalItems = allInvalid.Count
            };
        }

        var (items, total) = await _repository.GetPagedAsync(query, cancellationToken);
        var dtos = await BuildInvoiceDtosAsync(items, cancellationToken);

        return new PagedResult<EInvoiceDto>
        {
            Items = dtos,
            Page = page,
            PageSize = pageSize,
            TotalItems = total
        };
    }

    public async Task<EInvoiceDetailDto> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        RequireOwner();
        var invoice = await _repository.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy hóa đơn điện tử.");

        var dto = (await BuildInvoiceDtosAsync([invoice], cancellationToken))[0];
        var items = await BuildInvoiceItemsAsync(invoice, cancellationToken);
        return new EInvoiceDetailDto(dto, items);
    }

    public async Task<EInvoiceDto> CreateFromOrderAsync(
        CreateEInvoiceFromOrderRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        var order = await _repository.GetOrderWithDetailsAsync(request.OrderId, cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy đơn hàng để lập hóa đơn điện tử.");

        if (string.Equals(order.Status, "Cancelled", StringComparison.OrdinalIgnoreCase))
            throw new BusinessException("ORDER_CANCELLED", "Không thể lập hóa đơn điện tử cho đơn hàng đã hủy.");
        if (!string.IsNullOrWhiteSpace(order.TaxExcludeReason))
            throw new BusinessException("ORDER_EXCLUDED", "Đơn hàng nội bộ đã bị loại trừ khỏi sổ thuế nên không thể lập hóa đơn điện tử.");
        if (await _repository.ExistsForOrderAsync(order.Id, cancellationToken))
            throw new BusinessException("EINVOICE_EXISTS_FOR_ORDER", "Đơn hàng này đã có hóa đơn điện tử gốc. Vui lòng xem lại hoặc lập hóa đơn điều chỉnh.");

        var branch = await _repository.GetBranchAsync(order.BranchId, cancellationToken)
            ?? throw new BusinessException("BRANCH_INVALID", "Không tìm thấy chi nhánh phát hành hóa đơn.");
        if (!branch.IsActive)
            throw new BusinessException("BRANCH_INACTIVE", "Chi nhánh đã ngừng hoạt động nên không thể phát hành hóa đơn điện tử.");

        var tenant = await _taxRepository.GetCurrentTenantAsync(cancellationToken);
        var defaultSymbol = string.IsNullOrWhiteSpace(tenant?.DefaultInvoiceSymbol) ? "2C26MMT" : tenant!.DefaultInvoiceSymbol!;
        var netAmount = Math.Round(Math.Max(0m, order.FinalAmount - order.ReturnedAmount), 0, MidpointRounding.AwayFromZero);
        if (netAmount <= 0m)
            throw new BusinessException("INVALID_AMOUNT", "Đơn hàng có giá trị thuần bằng 0 nên không thể lập hóa đơn bán hàng gốc.");

        var vatTaxable = order.Details.Count == 0 || order.Details.Any(d => !d.IsDeleted && d.AppliedVatRate > 0m);
        var invoiceDate = request.InvoiceDate ?? HouseholdTaxService.ConvertToVietnamDate(order.OrderDate);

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
            PaymentMethod = !string.IsNullOrWhiteSpace(request.PaymentMethod)
                ? ValidateExplicitPaymentMethod(request.PaymentMethod)
                : NormalizePaymentMethod(order.PaymentMethod),
            BuyerType = request.BuyerType,
            BuyerName = TrimOrNull(request.BuyerName) ?? "Khách lẻ không lấy hóa đơn",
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
        var invoice = await _repository.GetByIdForUpdateAsync(id, cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy hóa đơn điện tử.");

        if (invoice.SubmissionStatus == EInvoiceSubmissionStatus.Submitted)
            throw new BusinessException("EINVOICE_ALREADY_SUBMITTED", "Hóa đơn điện tử đã nộp không thể chỉnh sửa; mọi sai sót phải lập hóa đơn điều chỉnh.");

        if (!string.IsNullOrWhiteSpace(request.InvoiceSymbol))
            invoice.InvoiceSymbol = request.InvoiceSymbol.Trim().ToUpperInvariant();
        if (request.InvoiceDate.HasValue)
            invoice.InvoiceDate = request.InvoiceDate.Value;
        if (!string.IsNullOrWhiteSpace(request.PaymentMethod))
            invoice.PaymentMethod = ValidateExplicitPaymentMethod(request.PaymentMethod);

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
        var origin = await _repository.GetByIdAsync(request.OriginalInvoiceId, cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy hóa đơn gốc để điều chỉnh.");

        // 1. Hóa đơn gốc phải ở trạng thái Đã nộp và là hóa đơn gốc ban đầu (chuẩn SePay /invoices/adjust)
        if (origin.SubmissionStatus != EInvoiceSubmissionStatus.Submitted)
            throw new BusinessException("INVALID_ORIGIN_INVOICE", "Chỉ được lập hóa đơn điều chỉnh cho hóa đơn gốc đã đánh dấu đã nộp.");
        if (origin.Nature != EInvoiceNature.Original)
            throw new BusinessException("INVALID_ORIGIN_INVOICE", "Vui lòng chọn trực tiếp hóa đơn gốc ban đầu để lập phiếu điều chỉnh.");
        if (request.InvoiceDate < origin.InvoiceDate)
            throw new BusinessException("INVALID_ADJUSTMENT_DATE", "Ngày lập hóa đơn điều chỉnh không được sớm hơn ngày phát hành hóa đơn gốc.");
        if (string.IsNullOrWhiteSpace(request.AdjustmentReason))
            throw new BusinessException("ADJUSTMENT_REASON_REQUIRED", "Vui lòng nhập lý do điều chỉnh hóa đơn.");

        // 2. Tính số tiền chuẩn: điều chỉnh thông tin bắt buộc bằng 0; tăng/giảm phải nguyên dương > 0
        var normalizedAmount = request.AdjustmentType == EInvoiceAdjustmentType.Info
            ? 0m
            : Math.Round(request.Amount, 0, MidpointRounding.AwayFromZero);

        if (request.AdjustmentType == EInvoiceAdjustmentType.Info && request.Amount != 0m)
            throw new BusinessException("INVALID_INFO_ADJUSTMENT_AMOUNT", "Hóa đơn điều chỉnh thông tin không thay đổi số tiền nên giá trị bắt buộc bằng 0 đồng.");
        if (request.AdjustmentType != EInvoiceAdjustmentType.Info && normalizedAmount <= 0m)
            throw new BusinessException("INVALID_AMOUNT", "Số tiền điều chỉnh tăng hoặc giảm phải lớn hơn 0 đồng.");

        // 3. Sinh mã tham chiếu tuần tự -DC1, -DC2 (chống trùng 409 EINVOICE_DOCUMENT_EXISTED)
        var existingCount = await _repository.CountAdjustmentsAsync(origin.Id, cancellationToken);
        var referenceCode = $"{origin.ReferenceCode}-DC{existingCount + 1}";

        var tenant = await _taxRepository.GetCurrentTenantAsync(cancellationToken);
        var yearSuffix = (request.InvoiceDate.Year % 100).ToString("D2");
        var symbol = string.IsNullOrWhiteSpace(tenant?.DefaultInvoiceSymbol)
            ? $"2C{yearSuffix}MMT"
            : Regex.Replace(tenant!.DefaultInvoiceSymbol!, @"^2C\d{2}", $"2C{yearSuffix}");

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
                ? ValidateExplicitPaymentMethod(request.PaymentMethod)
                : origin.PaymentMethod,
            BuyerType = request.BuyerType ?? origin.BuyerType,
            BuyerName = TrimOrNull(request.BuyerName) ?? origin.BuyerName,
            BuyerLegalName = TrimOrNull(request.BuyerLegalName) ?? origin.BuyerLegalName,
            BuyerTaxCode = TrimOrNull(request.BuyerTaxCode) ?? origin.BuyerTaxCode,
            BuyerNationalId = TrimOrNull(request.BuyerNationalId) ?? origin.BuyerNationalId,
            BuyerAddress = TrimOrNull(request.BuyerAddress) ?? origin.BuyerAddress,
            BuyerEmail = TrimOrNull(request.BuyerEmail) ?? origin.BuyerEmail,
            BuyerPhone = TrimOrNull(request.BuyerPhone) ?? origin.BuyerPhone,
            BuyerCode = TrimOrNull(request.BuyerCode) ?? origin.BuyerCode,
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
        if (request.Items == null || request.Items.Count == 0)
            throw new BusinessException("ITEMS_REQUIRED", "Vui lòng chọn ít nhất một hóa đơn điện tử để xác nhận đã nộp.");

        var numberById = new Dictionary<Guid, string?>(request.Items.Count);
        foreach (var item in request.Items)
        {
            var cleanedNumber = TrimOrNull(item.InvoiceNumber);
            if (!string.IsNullOrEmpty(cleanedNumber) && !InvoiceNumberRegex.IsMatch(cleanedNumber))
            {
                throw new BusinessException(
                    "INVALID_INVOICE_NUMBER",
                    "Số hóa đơn chỉ được gồm từ 1 đến 8 chữ số (ví dụ: 00000123).");
            }
            numberById[item.Id] = cleanedNumber;
        }

        var ids = request.Items.Select(x => x.Id).Distinct().ToList();
        var invoices = await _repository.GetByIdsForUpdateAsync(ids, cancellationToken);
        if (invoices.Count != ids.Count)
            throw new NotFoundException("Có hóa đơn không tồn tại trong hệ thống để xác nhận đã nộp.");

        // 1. Chặn Hard-Block ở BE: không cho đánh dấu Đã nộp nếu hóa đơn còn thiếu trường chuẩn SePay
        var pendingInvoices = invoices.Where(x => x.SubmissionStatus != EInvoiceSubmissionStatus.Submitted).ToList();
        if (pendingInvoices.Count > 0)
        {
            var checkedDtos = await BuildInvoiceDtosAsync(pendingInvoices, cancellationToken);
            var invalid = checkedDtos.Where(d => !d.IsValidForSePay).ToList();
            if (invalid.Count > 0)
            {
                var detail = string.Join(" | ", invalid.Take(3).Select(x => $"{x.ReferenceCode}: {string.Join("; ", x.ValidationErrors)}"));
                throw new BusinessException(
                    "EINVOICE_VALIDATION_FAILED",
                    $"Có {invalid.Count} hóa đơn chưa đạt chuẩn kiểm duyệt nên chưa thể đánh dấu đã nộp: {detail}");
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

    public async Task<IReadOnlyList<EInvoiceDto>> GetValidatedListForExportAsync(
        ExportEInvoicesRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        var (_, dtos) = await LoadAndValidateForExportAsync(request, cancellationToken);
        return dtos;
    }

    public async Task<SePayExportBundleDto> ExportSePayJsonBundleAsync(
        ExportEInvoicesRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireOwner();
        var (invoices, dtos) = await LoadAndValidateForExportAsync(request, cancellationToken);

        // 1. Batch load chi tiết mặt hàng 1 lần duy nhất cho mọi hóa đơn gốc (loại bỏ N+1 query)
        var originalOrderIds = invoices
            .Where(i => i.Nature == EInvoiceNature.Original && i.OrderId.HasValue)
            .Select(i => i.OrderId!.Value)
            .Distinct()
            .ToList();
        var orderDetailsMap = await _repository.GetOrderDetailsByOrderIdsMapAsync(originalOrderIds, cancellationToken);
        var originRefById = dtos.ToDictionary(d => d.Id, d => d.OriginalReferenceCode);

        // 2. Dựng JSON đúng cấu trúc SePay eInvoice Sandbox API v1 (/v1/invoices/create và /v1/invoices/adjust)
        var createPayloads = new List<object>();
        var adjustPayloads = new List<object>();

        foreach (var invoice in invoices)
        {
            orderDetailsMap.TryGetValue(invoice.OrderId ?? Guid.Empty, out var details);
            var items = BuildInvoiceItemsFromDetails(invoice, details);
            var buyerPayload = BuildSePayBuyerObject(invoice);
            var itemPayloads = items.Select(it => new
            {
                line_number = it.LineNumber,
                line_type = it.LineType,
                item_code = it.ItemCode,
                item_name = it.ItemName,
                unit = it.UnitName,
                quantity = it.Quantity,
                unit_price = it.UnitPrice,
                discount_amount = it.DiscountAmount,
                total_amount = (long)Math.Round(it.LineTotal, 0, MidpointRounding.AwayFromZero)
            }).ToList();

            if (invoice.Nature == EInvoiceNature.Original)
            {
                createPayloads.Add(new
                {
                    reference_code = invoice.ReferenceCode,
                    template_code = "2",
                    invoice_series = invoice.InvoiceSymbol,
                    issued_date = invoice.InvoiceDate.ToString("yyyy-MM-dd"),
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
                    origin_invoice_code = originRef ?? string.Empty,
                    template_code = "2",
                    invoice_series = invoice.InvoiceSymbol,
                    issued_date = invoice.InvoiceDate.ToString("yyyy-MM-dd"),
                    currency = "VND",
                    payment_method = invoice.PaymentMethod,
                    adjustment_type = adjType,
                    adjustment_reason = invoice.AdjustmentReason ?? string.Empty,
                    buyer = buyerPayload,
                    items = itemPayloads,
                    total_amount = (long)Math.Round(invoice.Amount, 0, MidpointRounding.AwayFromZero)
                });
            }
        }

        return new SePayExportBundleDto(DateTime.UtcNow, invoices.Count, createPayloads, adjustPayloads);
    }

    private async Task<(IReadOnlyList<EInvoice> Invoices, IReadOnlyList<EInvoiceDto> Dtos)> LoadAndValidateForExportAsync(
        ExportEInvoicesRequest request,
        CancellationToken cancellationToken)
    {
        if (request.InvoiceIds is not { Count: > 0 })
            ValidateDateFilters(request.Year, request.Quarter, request.FromDate, request.ToDate);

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

    public async Task<IReadOnlyList<EInvoiceDto>> BuildInvoiceDtosAsync(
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

    public static IReadOnlyList<string> ValidateForSePay(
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

        // 3. Chi nhánh phát hành phải đang hoạt động
        if (branch == null || !branch.IsActive)
        {
            errors.Add("Chi nhánh phát hành đã ngừng hoạt động hoặc không hợp lệ.");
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
            if (string.IsNullOrWhiteSpace(invoice.AdjustmentReason))
                errors.Add("Hóa đơn điều chỉnh bắt buộc có lý do điều chỉnh.");
            if (invoice.AdjustmentType == EInvoiceAdjustmentType.Info && invoice.Amount != 0m)
                errors.Add("Hóa đơn điều chỉnh thông tin bắt buộc có tổng tiền bằng 0 đồng.");
            if (invoice.AdjustmentType is EInvoiceAdjustmentType.Increase or EInvoiceAdjustmentType.Decrease && invoice.Amount <= 0m)
                errors.Add("Hóa đơn điều chỉnh tăng hoặc giảm phải có số tiền lớn hơn 0 đồng.");
        }

        return errors;
    }

    public static string NormalizePaymentMethod(string? raw)
    {
        var value = (raw ?? string.Empty).Trim().ToUpperInvariant();
        return value switch
        {
            "TM" or "CASH" or "TIENMAT" => "TM",
            "CK" or "BANK" or "BANK_TRANSFER" or "TRANSFER" or "QR" or "VIETQR" or "SEPAY" => "CK",
            "TM/CK" or "MIXED" => "TM/CK",
            "KHAC" or "OTHER" => "KHAC",
            _ => "TM"
        };
    }

    private async Task<IReadOnlyList<EInvoiceItemDto>> BuildInvoiceItemsAsync(
        EInvoice invoice,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<OrderDetail>? details = null;
        if (invoice.Nature == EInvoiceNature.Original && invoice.OrderId.HasValue)
            details = await _repository.GetOrderDetailsByOrderIdAsync(invoice.OrderId.Value, cancellationToken);

        return BuildInvoiceItemsFromDetails(invoice, details);
    }

    private static IReadOnlyList<EInvoiceItemDto> BuildInvoiceItemsFromDetails(
        EInvoice invoice,
        IReadOnlyList<OrderDetail>? details)
    {
        if (invoice.Nature == EInvoiceNature.Original && details is { Count: > 0 })
        {
            return details.Select((d, idx) =>
            {
                var lineTotal = d.IsGift ? 0m : Math.Max(0m, Math.Round((d.UnitPrice * d.Qty) - d.DiscountAmount, 0, MidpointRounding.AwayFromZero));
                return new EInvoiceItemDto(
                    LineNumber: d.LineNumber > 0 ? d.LineNumber : idx + 1,
                    ItemCode: d.Product?.ProductCode ?? $"SP-{idx + 1:D2}",
                    ItemName: d.Product?.Name ?? "Hàng hóa bán lẻ",
                    UnitName: string.IsNullOrWhiteSpace(d.UnitName) ? "Cái" : d.UnitName!,
                    Quantity: d.Qty,
                    UnitPrice: d.IsGift ? 0m : d.UnitPrice,
                    DiscountAmount: d.DiscountAmount,
                    LineTotal: lineTotal,
                    LineType: d.IsGift ? 2 : 1);
            }).ToList();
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

    private static string ValidateExplicitPaymentMethod(string raw)
    {
        var normalized = raw.Trim().ToUpperInvariant();
        if (!ValidPaymentMethods.Contains(normalized))
        {
            throw new BusinessException(
                "INVALID_PAYMENT_METHOD",
                "Hình thức thanh toán chỉ chấp nhận Tiền mặt, Chuyển khoản, Tiền mặt và Chuyển khoản hoặc Khác.");
        }
        return normalized;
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

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void RequireOwner() => TenantRoleGuard.RequireStoreOwner(_tenantContext, "hóa đơn điện tử");
}
