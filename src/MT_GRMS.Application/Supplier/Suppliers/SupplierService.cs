using MT_GRMS.Domain.Common;
using MT_GRMS.Application.Auth;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.Suppliers.Dtos;
using MT_GRMS.Application.Suppliers.Validators;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Suppliers;

public class SupplierService : ISupplierService
{
    private readonly ISupplierRepository _supplierRepository; // Truy vấn và cập nhật dữ liệu nhà cung cấp.
    private readonly IUnitOfWork _unitOfWork; // Lưu thay đổi và quản lý transaction cho các thao tác liên quan.
    private readonly ITenantContext _tenantContext; // Tenant, tài khoản, role và chi nhánh của người đang đăng nhập.
    private readonly ICashbookService? _cashbookService; // Đồng bộ chi tiền sổ quỹ khi trả nợ NCC qua tiền mặt/chuyển khoản.

    /// <summary>Nhận repository, unit of work và ngữ cảnh đăng nhập để xử lý nghiệp vụ nhà cung cấp.</summary>
    public SupplierService(
        ISupplierRepository supplierRepository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        ICashbookService? cashbookService = null,
        IEmailService? emailService = null,
        IUserRepository? userRepository = null)
    {
        _supplierRepository = supplierRepository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _cashbookService = cashbookService;
        _ = emailService;
        _ = userRepository;
    }

    /// <summary>Kiểm tra bộ lọc, lấy danh sách phân trang, tính công nợ theo quyền và map sang SupplierSummaryDto.</summary>
    public async Task<PagedResult<SupplierSummaryDto>> GetSuppliersAsync(SupplierQueryFilter filter, CancellationToken cancellationToken = default)
    {
        // 1. Kiểm tra phân trang, trạng thái và các bộ lọc được hỗ trợ.
        await ValidateCommandAsync(new SupplierQueryFilterValidator(), filter, cancellationToken);

        // 2. Lấy dữ liệu của trang và tổng số NCC khớp điều kiện trước khi phân trang.
        var branchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, filter.BranchId);
        var (items, totalCount) = await _supplierRepository.GetPagedListAsync(
            filter.SearchTerm,
            filter.Status,
            filter.CategoryId,
            filter.PageIndex,
            filter.PageSize,
            filter.Code,
            filter.Name,
            filter.ContactPerson,
            filter.Phone,
            filter.SupplierIds,
            filter.ProductIds,
            filter.ContactPersons,
            filter.Phones,
            filter.Codes,
            filter.Names,
            filter.Category,
            cancellationToken,
            branchId);

        // 3. Tính dư nợ thực tế từ SupplierDebtHistories (ẩn công nợ = 0 với người không phải Owner/Admin).
        var isOwner = SupplierAccess.IsStoreOwner(_tenantContext);
        var debtBySupplierId = isOwner && items.Count > 0
            ? await _supplierRepository.GetDebtBalancesBySupplierIdsAsync(
                items.Select(s => s.Id).ToList(),
                branchId,
                cancellationToken)
            : new Dictionary<Guid, decimal>();

        var dtos = items.Select(s => new SupplierSummaryDto
        {
            Id = s.Id,
            BranchId = s.BranchId,
            BranchName = s.Branch?.Name,
            Code = s.Code,
            Name = s.Name,
            TradeName = s.TradeName,
            Phone = s.Phone,
            ContactPerson = s.ContactPerson,
            TaxCode = s.TaxCode,
            Email = s.Email,
            Status = s.Status,
            CurrentDebt = isOwner ? debtBySupplierId.GetValueOrDefault(s.Id, 0m) : 0m,
            OverdueDebt = 0,
            Address = s.Address,
            Notes = s.Notes,
            CompanyName = s.CompanyName,
            InvoiceAddress = s.InvoiceAddress,
            BankName = s.BankName,
            BankAccountNumber = s.BankAccount,
            BankAccountHolder = s.AccountHolder,
            CreatedAt = s.CreatedAt
        }).ToList();

        // 5. Trả các dòng của trang cùng thông tin phân trang cho FE.
        return new PagedResult<SupplierSummaryDto>
        {
            Items = dtos,
            Page = filter.PageIndex,
            PageSize = filter.PageSize,
            TotalItems = totalCount
        };
    }

    /// <summary>Lấy chi tiết nhà cung cấp theo ID, kiểm tra quyền xem và ẩn công nợ với người không phải Owner/Admin.</summary>
    public async Task<SupplierDetailDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(id, cancellationToken);
        if (supplier == null) return null;
        if (!SupplierAccess.CanViewSupplier(_tenantContext, supplier)) return null;

        var dto = await MapToDetailDtoAsync(supplier, cancellationToken);
        if (SupplierAccess.IsStoreOwner(_tenantContext))
        {
            var effectiveBranchId = supplier.BranchId ?? BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, null);
            var histories = await _supplierRepository.GetDebtHistoriesForAgingAsync(supplier.Id, effectiveBranchId, cancellationToken);
            var (currentDebt, aging) = CalculateDebtAndAging(histories, DateTime.UtcNow);
            dto.CurrentDebt = currentDebt;
            dto.OverdueDebt = aging.TotalOverdue;
        }
        else
        {
            dto.CurrentDebt = 0;
            dto.OverdueDebt = 0;
        }

        return dto;
    }

    /// <summary>Kiểm tra quyền và dữ liệu, sinh mã nếu thiếu, kiểm tra trùng mã/MST, lưu NCC rồi trả DTO chi tiết.</summary>
    public async Task<SupplierDetailDto> CreateSupplierAsync(CreateSupplierCommand command, CancellationToken cancellationToken = default)
    {
        // 1. Kiểm tra quyền trước khi kiểm tra dữ liệu và thao tác ghi.
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        // 2. Kiểm tra tên, điện thoại, email, độ dài và các giá trị enum trong request.
        await ValidateCommandAsync(new CreateSupplierCommandValidator(), command, cancellationToken);
        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await _supplierRepository.AcquireCreationLockAsync(token);
            // Không tin BranchId từ FE: phải tồn tại, còn hoạt động và thuộc tenant hiện tại.
            if (!await _supplierRepository.IsActiveBranchAsync(command.BranchId, token))
                throw new BusinessException("INVALID_BRANCH", "Chi nhánh không tồn tại hoặc đã ngừng hoạt động.");


            // 3. Dùng mã được nhập; nếu bỏ trống thì sinh mã theo ngày UTC và số NCC tạo trong ngày.
            var code = command.Code?.Trim();
            if (string.IsNullOrWhiteSpace(code))
            {
                var datePart = DateTime.UtcNow.ToString("yyyyMMdd");
                var countToday = await _supplierRepository.CountTodayAsync(token);
                code = $"SUP-{datePart}-{(countToday + 1):D4}";
            }

            // 4. Chặn trùng mã nhà cung cấp trong phạm vi tenant hiện tại.
            var exists = await _supplierRepository.ExistsByCodeAsync(code, token);
            if (exists)
            {
                throw new BusinessException("DUPLICATE_SUPPLIER_CODE", $"Mã nhà cung cấp '{code}' đã tồn tại trong hệ thống.");
            }

            // 5. Chuẩn hóa MST và chặn MST đã được dùng bởi NCC khác.
            var taxCode = command.TaxCode?.Trim();
            if (!string.IsNullOrWhiteSpace(taxCode)
                && await _supplierRepository.ExistsByTaxCodeInBranchAsync(taxCode, command.BranchId, null, token))
            {
                throw new BusinessException("DUPLICATE_TAX_CODE", $"Mã số thuế '{taxCode}' đã tồn tại cho một nhà cung cấp khác trong hệ thống.");
            }

            // 6. Map request sang entity, trim các chuỗi trước khi lưu; không tạo số dư công nợ giả.
            await EnsureUniquePhoneAsync(command.Phone, command.BranchId, null, token);

            var supplier = new Supplier
            {
                BranchId = command.BranchId,
                Code = code,
                Name = command.Name.Trim(),
                TradeName = command.TradeName?.Trim(),
                TaxCode = taxCode,
                Phone = VietnamPhoneNumber.Normalize(command.Phone),
                Email = string.IsNullOrWhiteSpace(command.Email) ? null : command.Email.Trim(),
                Address = command.Address?.Trim(),
                Ward = command.Ward?.Trim(),
                ContactPerson = command.ContactPerson?.Trim() ?? string.Empty,
                Status = command.Status,
                BankName = command.BankName?.Trim(),
                BankAccount = command.BankAccountNumber?.Trim(),
                AccountHolder = command.BankAccountHolder?.Trim(),
                Notes = command.Notes?.Trim(),
            };

            // 7. Thêm hồ sơ và lưu xuống bảng Suppliers; bước này không ghi lịch sử công nợ.
            await _supplierRepository.AddAsync(supplier, token);
            await _unitOfWork.SaveChangesAsync(token);

            // 8. Trả thông tin NCC vừa tạo theo cùng DTO chi tiết mà FE đang sử dụng.
            var saved = await _supplierRepository.GetByIdWithDetailsAsync(supplier.Id, token) ?? supplier;
            return await MapToDetailDtoAsync(saved, token);
        }, cancellationToken);
    }

    /// <summary>Validate và cập nhật đầy đủ hồ sơ NCC; giữ nguyên lịch sử giao dịch.</summary>
    public async Task<SupplierDetailDto> UpdateSupplierAsync(Guid id, UpdateSupplierCommand command, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        await ValidateCommandAsync(new UpdateSupplierCommandValidator(), command, cancellationToken);

        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(id, cancellationToken);
        if (supplier == null)
        {
            throw new NotFoundException("Nhà cung cấp", id);
        }

        var normalizedTaxCode = command.TaxCode?.Trim();
        if (!string.IsNullOrWhiteSpace(normalizedTaxCode)
            && await _supplierRepository.ExistsByTaxCodeInBranchAsync(normalizedTaxCode, supplier.BranchId, id, cancellationToken))
        {
            throw new BusinessException("DUPLICATE_TAX_CODE", $"Mã số thuế '{normalizedTaxCode}' đã tồn tại cho một nhà cung cấp khác trong hệ thống.");
        }

        await EnsureUniquePhoneAsync(command.Phone, supplier.BranchId, supplier.Id, cancellationToken);

        supplier.Name = command.Name.Trim();
        supplier.TradeName = command.TradeName?.Trim();
        supplier.TaxCode = normalizedTaxCode;
        supplier.Phone = VietnamPhoneNumber.Normalize(command.Phone);
        supplier.Email = command.Email?.Trim();
        supplier.Address = command.Address?.Trim();
        supplier.Ward = command.Ward?.Trim();
        supplier.ContactPerson = command.ContactPerson?.Trim() ?? string.Empty;
        supplier.BankName = command.BankName?.Trim();
        supplier.BankAccount = command.BankAccountNumber?.Trim();
        supplier.AccountHolder = command.BankAccountHolder?.Trim();
        supplier.CompanyName = command.CompanyName?.Trim();
        supplier.InvoiceAddress = command.InvoiceAddress?.Trim();
        supplier.Notes = command.Notes?.Trim();
        if (command.Status.HasValue)
        {
            supplier.Status = command.Status.Value;
        }

        _supplierRepository.Update(supplier);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return await MapToDetailDtoAsync(supplier, cancellationToken);
    }

    /// <summary>Validate và cập nhật thông tin cơ bản, giữ nguyên dữ liệu ngân hàng và các trường không thuộc yêu cầu.</summary>
    public async Task<SupplierDetailDto> UpdateBasicSupplierAsync(Guid id, UpdateBasicSupplierCommand command, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        await ValidateCommandAsync(new UpdateBasicSupplierCommandValidator(), command, cancellationToken);

        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(id, cancellationToken);
        if (supplier == null)
        {
            throw new NotFoundException("Nhà cung cấp", id);
        }

        await EnsureUniquePhoneAsync(command.Phone, supplier.BranchId, supplier.Id, cancellationToken);

        supplier.Name = command.Name.Trim();
        supplier.ContactPerson = command.ContactPerson?.Trim() ?? string.Empty;
        supplier.Phone = VietnamPhoneNumber.Normalize(command.Phone);
        supplier.Status = command.Status;
        if (command.Email != null)
        {
            supplier.Email = string.IsNullOrWhiteSpace(command.Email) ? null : command.Email.Trim();
        }
        if (command.TaxCode != null)
        {
            var trimmedTax = command.TaxCode.Trim();
            if (!string.IsNullOrWhiteSpace(trimmedTax)
                && await _supplierRepository.ExistsByTaxCodeInBranchAsync(trimmedTax, supplier.BranchId, id, cancellationToken))
            {
                throw new BusinessException("DUPLICATE_TAX_CODE", $"Mã số thuế '{trimmedTax}' đã tồn tại cho một nhà cung cấp khác trong hệ thống.");
            }
            supplier.TaxCode = trimmedTax;
        }
        if (command.Address != null)
        {
            supplier.Address = command.Address.Trim();
        }
        if (command.Notes != null)
        {
            supplier.Notes = command.Notes.Trim();
        }

        _supplierRepository.Update(supplier);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return await MapToDetailDtoAsync(supplier, cancellationToken);
    }

    /// <summary>Kiểm tra quyền và dữ liệu ngân hàng rồi cập nhật tài khoản của nhà cung cấp.</summary>
    public async Task<SupplierDetailDto> UpdateBankAsync(Guid id, UpdateSupplierBankCommand command, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        await ValidateCommandAsync(new UpdateSupplierBankCommandValidator(), command, cancellationToken);

        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(id, cancellationToken);
        if (supplier == null)
        {
            throw new NotFoundException("Nhà cung cấp", id);
        }

        supplier.BankName = string.IsNullOrWhiteSpace(command.BankName) ? null : command.BankName.Trim();
        supplier.BankAccount = string.IsNullOrWhiteSpace(command.BankAccountNumber) ? null : command.BankAccountNumber.Trim();
        supplier.AccountHolder = string.IsNullOrWhiteSpace(command.BankAccountHolder) ? null : command.BankAccountHolder.Trim().ToUpperInvariant();

        _supplierRepository.Update(supplier);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return await MapToDetailDtoAsync(supplier, cancellationToken);
    }

    /// <summary>Kiểm tra quyền, thông tin hóa đơn và trùng MST trước khi cập nhật hồ sơ VAT.</summary>
    public async Task<SupplierDetailDto> UpdateVatAsync(Guid id, UpdateSupplierVatCommand command, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        await ValidateCommandAsync(new UpdateSupplierVatCommandValidator(), command, cancellationToken);

        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(id, cancellationToken);
        if (supplier == null)
        {
            throw new NotFoundException("Nhà cung cấp", id);
        }

        supplier.CompanyName = string.IsNullOrWhiteSpace(command.CompanyName) ? null : command.CompanyName.Trim();
        if (command.TaxCode != null)
        {
            supplier.TaxCode = string.IsNullOrWhiteSpace(command.TaxCode) ? null : command.TaxCode.Trim();
        }
        supplier.InvoiceAddress = string.IsNullOrWhiteSpace(command.InvoiceAddress) ? null : command.InvoiceAddress.Trim();

        _supplierRepository.Update(supplier);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return await MapToDetailDtoAsync(supplier, cancellationToken);
    }

    /// <summary>Kiểm tra quyền và trạng thái hợp lệ trước khi đổi trạng thái hoạt động của NCC.</summary>
    public async Task<SupplierDetailDto> UpdateStatusAsync(Guid id, UpdateSupplierStatusRequest request, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        if (!Enum.IsDefined(typeof(SupplierStatus), request.Status))
        {
            throw new BusinessException("VALIDATION_ERROR", "Trạng thái nhà cung cấp không hợp lệ.");
        }

        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(id, cancellationToken);
        if (supplier == null)
        {
            throw new NotFoundException("Nhà cung cấp", id);
        }

        supplier.Status = request.Status;
        _supplierRepository.Update(supplier);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return await MapToDetailDtoAsync(supplier, cancellationToken);
    }

    /// <summary>Chỉ cho Owner/Admin xóa mềm nhà cung cấp chưa có lịch sử giao dịch công nợ.</summary>
    public async Task DeleteSupplierAsync(Guid id, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var supplier = await _supplierRepository.GetByIdAsync(id, token);
            if (supplier == null)
            {
                throw new NotFoundException("Nhà cung cấp", id);
            }

            var reason = await _supplierRepository.GetDeletionBlockReasonAsync(id, token);
            if (reason != null)
                throw new BusinessException("SUPPLIER_HAS_HISTORY", reason);

            _supplierRepository.Delete(supplier);
            await _unitOfWork.SaveChangesAsync(token);
        }, cancellationToken, System.Data.IsolationLevel.Serializable);
    }

    /// <summary>Map hồ sơ sang DTO chi tiết.</summary>
    private static Task<SupplierDetailDto> MapToDetailDtoAsync(Supplier s, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.FromResult(new SupplierDetailDto
        {
            Id = s.Id,
            BranchId = s.BranchId,
            BranchName = s.Branch?.Name,
            Code = s.Code,
            Name = s.Name,
            TradeName = s.TradeName,
            Phone = s.Phone,
            Email = s.Email,
            Status = s.Status,
            CurrentDebt = 0,
            OverdueDebt = 0,
            CreatedAt = s.CreatedAt,
            TaxCode = s.TaxCode,
            Address = s.Address,
            Ward = s.Ward,
            ContactPerson = s.ContactPerson,
            BankName = s.BankName,
            BankAccountNumber = s.BankAccount ?? s.BankAccountNumber,
            BankAccountHolder = s.AccountHolder ?? s.BankAccountHolder,
            CompanyName = s.CompanyName,
            InvoiceAddress = s.InvoiceAddress,
            Notes = s.Notes
        });
    }

    /// <summary>Lấy gợi ý tìm kiếm theo từ khóa; kết quả gồm các nhóm được repository hỗ trợ.</summary>
    public async Task<SupplierSearchSuggestionsDto> GetSearchSuggestionsAsync(string query, int limit = 10, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new SupplierSearchSuggestionsDto();
        }

        return await _supplierRepository.GetSearchSuggestionsAsync(query.Trim(), limit, cancellationToken);
    }

    /// <summary>Tính tổng hợp công nợ hiện tại và phân nhóm tuổi nợ FIFO từ sổ cái SupplierDebtHistories.</summary>
    public async Task<SupplierApSummaryDto> GetApSummaryAsync(Guid supplierId, CancellationToken cancellationToken = default)
    {
        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(supplierId, cancellationToken);
        if (supplier == null || !SupplierAccess.CanViewSupplier(_tenantContext, supplier))
            throw new NotFoundException("Nhà cung cấp", supplierId);

        if (!SupplierAccess.IsStoreOwner(_tenantContext))
        {
            return new SupplierApSummaryDto { SupplierId = supplierId };
        }

        var effectiveBranchId = supplier.BranchId ?? BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, null);
        var histories = await _supplierRepository.GetDebtHistoriesForAgingAsync(supplierId, effectiveBranchId, cancellationToken);
        var openDrafts = await _supplierRepository.CountOpenDraftReceiptsAsync(supplierId, effectiveBranchId, cancellationToken);
        var (currentDebt, aging) = CalculateDebtAndAging(histories, DateTime.UtcNow);

        return new SupplierApSummaryDto
        {
            SupplierId = supplierId,
            CurrentDebt = currentDebt,
            OverdueDebt = aging.TotalOverdue,
            OpenPurchaseOrderCount = openDrafts,
            Aging = aging
        };
    }

    /// <summary>Truy vấn sổ cái công nợ SupplierDebtHistories (gồm Nhập hàng, Thanh toán, Trả hàng nhập, Hủy phiếu nhập).</summary>
    public async Task<PagedResult<SupplierAPLedgerDto>> GetAPLedgerAsync(
        Guid supplierId,
        DateTime? fromDate,
        DateTime? toDate,
        int pageIndex = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default,
        string? docType = null)
    {
        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(supplierId, cancellationToken);
        if (supplier == null || !SupplierAccess.CanViewSupplier(_tenantContext, supplier))
            throw new NotFoundException("Nhà cung cấp", supplierId);

        var safePage = Math.Max(1, pageIndex);
        var safeSize = Math.Clamp(pageSize, 1, 200);

        if (!SupplierAccess.IsStoreOwner(_tenantContext))
        {
            return new PagedResult<SupplierAPLedgerDto>
            {
                Items = Array.Empty<SupplierAPLedgerDto>(),
                Page = safePage,
                PageSize = safeSize,
                TotalItems = 0
            };
        }

        APDocType? parsedDocType = null;
        if (!string.IsNullOrWhiteSpace(docType))
        {
            parsedDocType = ParseDocType(docType);
        }

        var effectiveBranchId = supplier.BranchId ?? BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, null);
        var (items, totalCount) = await _supplierRepository.GetAPLedgerPagedAsync(
            supplierId,
            effectiveBranchId,
            fromDate,
            toDate,
            parsedDocType,
            safePage,
            safeSize,
            cancellationToken);

        return new PagedResult<SupplierAPLedgerDto>
        {
            Items = items.Select(MapToAPLedgerDto).ToList(),
            Page = safePage,
            PageSize = safeSize,
            TotalItems = totalCount
        };
    }

    /// <summary>Ghi nhận biến động công nợ thủ công (thanh toán trả nợ, chiết khấu, điều chỉnh) và đồng bộ Cashbook.</summary>
    public async Task<SupplierAPLedgerDto> RecordAPTransactionAsync(
        RecordAPTransactionCommand command,
        CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        if (command.SupplierId == Guid.Empty)
            throw new BusinessException("VALIDATION_ERROR", "Thiếu mã nhà cung cấp.");
        if (command.Amount <= 0m)
            throw new BusinessException("VALIDATION_ERROR", "Số tiền giao dịch phải lớn hơn 0.");
        if (command.Direction is not (1 or -1))
            throw new BusinessException("VALIDATION_ERROR", "Hướng biến động công nợ phải là 1 (tăng nợ) hoặc -1 (giảm nợ).");
        if (string.IsNullOrWhiteSpace(command.Description))
            throw new BusinessException("VALIDATION_ERROR", "Vui lòng nhập nội dung diễn giải giao dịch công nợ.");

        var docType = ParseDocType(command.DocType);
        var normalizedPaymentMethod = NormalizePaymentMethod(command.PaymentMethod);
        var idempotencyKey = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim();

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var supplier = await _supplierRepository.GetByIdWithDetailsAsync(command.SupplierId, token);
            if (supplier == null || !SupplierAccess.CanViewSupplier(_tenantContext, supplier))
                throw new NotFoundException("Nhà cung cấp", command.SupplierId);

            // Chống ghi trùng theo IdempotencyKey
            if (!string.IsNullOrEmpty(idempotencyKey))
            {
                var existing = await _supplierRepository.GetDebtHistoryByIdempotencyKeyAsync(supplier.Id, idempotencyKey, token);
                if (existing != null)
                    return MapToAPLedgerDto(existing);
            }

            var effectiveBranchId = command.BranchId ?? supplier.BranchId ?? _tenantContext.CurrentBranchId;
            var balances = await _supplierRepository.GetDebtBalancesBySupplierIdsAsync(new[] { supplier.Id }, effectiveBranchId, token);
            var currentDebt = balances.GetValueOrDefault(supplier.Id, 0m);

            var amount = Math.Round(command.Amount, 2, MidpointRounding.AwayFromZero);
            var nowUtc = DateTime.UtcNow;
            var txDate = command.TransactionDate.HasValue
                ? DateTime.SpecifyKind(command.TransactionDate.Value, DateTimeKind.Utc)
                : nowUtc;

            var docNo = string.IsNullOrWhiteSpace(command.DocNo)
                ? $"{(docType == APDocType.PaymentVoucher ? "PCN" : "DCN")}-{nowUtc:yyyyMMddHHmmss}"
                : command.DocNo.Trim();

            var actorName = !string.IsNullOrWhiteSpace(command.CreatedByName)
                ? command.CreatedByName.Trim()
                : (!string.IsNullOrWhiteSpace(_tenantContext.CurrentUserName) ? _tenantContext.CurrentUserName!.Trim() : "Chủ cửa hàng");

            var baseDescription = command.Description.Trim();
            var normalizedRefNo = string.IsNullOrWhiteSpace(command.ReferenceNo) ? null : command.ReferenceNo.Trim();
            var actorId = _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : (Guid?)null;

            // Chuẩn hóa và đối soát phân bổ vào từng phiếu nhập còn nợ (khi thanh toán công nợ)
            var requestedAllocations = (command.Allocations ?? new List<SupplierPaymentAllocationItemDto>())
                .Where(a => a != null && a.Amount > 0m)
                .Select(a => (a.GoodsReceiptId, Amount: Math.Round(a.Amount, 2, MidpointRounding.AwayFromZero)))
                .Where(a => a.Amount > 0m)
                .ToList();

            var entriesToSave = new List<SupplierDebtHistory>();

            if (docType == APDocType.PaymentVoucher && command.Direction == -1 && requestedAllocations.Count > 0)
            {
                if (requestedAllocations.Any(a => a.GoodsReceiptId == Guid.Empty))
                    throw new BusinessException("VALIDATION_ERROR", "Thiếu mã phiếu nhập trong danh sách phân bổ thanh toán.");

                if (requestedAllocations.Select(a => a.GoodsReceiptId).Distinct().Count() != requestedAllocations.Count)
                    throw new BusinessException("VALIDATION_ERROR", "Danh sách phân bổ không được chứa trùng phiếu nhập.");

                var allocatedSum = requestedAllocations.Sum(a => a.Amount);
                if (allocatedSum > amount)
                    throw new BusinessException("VALIDATION_ERROR", $"Tổng tiền phân bổ ({allocatedSum:N0} đ) vượt quá số tiền thanh toán ({amount:N0} đ).");

                var completedReceipts = await _supplierRepository.GetCompletedReceiptsForOpenBillsAsync(supplier.Id, effectiveBranchId, token);
                var histories = await _supplierRepository.GetDebtHistoriesForAgingAsync(supplier.Id, effectiveBranchId, token);
                var openBillsById = ComputeOpenBills(completedReceipts, histories)
                    .ToDictionary(b => b.GoodsReceiptId);

                var runningDebt = currentDebt;
                var idx = 0;

                foreach (var alloc in requestedAllocations)
                {
                    if (!openBillsById.TryGetValue(alloc.GoodsReceiptId, out var bill))
                        throw new BusinessException("INVALID_ALLOCATION", "Phiếu nhập được chọn phân bổ không tồn tại hoặc đã thanh toán hết công nợ.");

                    if (alloc.Amount > bill.RemainingDue)
                        throw new BusinessException(
                            "ALLOCATION_EXCEEDS_DUE",
                            $"Số tiền phân bổ cho phiếu {bill.DocNo} ({alloc.Amount:N0} đ) vượt quá số còn cần trả ({bill.RemainingDue:N0} đ).");

                    runningDebt -= alloc.Amount;
                    var allocDesc = baseDescription.Contains(bill.DocNo, StringComparison.OrdinalIgnoreCase)
                        ? baseDescription
                        : $"{baseDescription} ({bill.DocNo})";
                    if (allocDesc.Length > 500)
                        allocDesc = allocDesc[..500];

                    entriesToSave.Add(new SupplierDebtHistory
                    {
                        TenantId = _tenantContext.CurrentTenantId,
                        SupplierId = supplier.Id,
                        BranchId = effectiveBranchId,
                        GoodsReceiptId = alloc.GoodsReceiptId,
                        TransactionDate = txDate.AddMilliseconds(idx),
                        DocType = docType,
                        DocNo = docNo,
                        Description = allocDesc,
                        Amount = alloc.Amount,
                        Direction = -1,
                        BalanceAfter = runningDebt,
                        CreatedByName = actorName,
                        IdempotencyKey = idx == 0 ? idempotencyKey : null,
                        PaymentMethod = normalizedPaymentMethod,
                        ReferenceNo = normalizedRefNo,
                        CreatedBy = actorId,
                        CreatedAt = nowUtc.AddMilliseconds(idx)
                    });
                    idx++;
                }

                var unallocatedRemainder = Math.Round(amount - allocatedSum, 2, MidpointRounding.AwayFromZero);
                if (unallocatedRemainder > 0m)
                {
                    runningDebt -= unallocatedRemainder;
                    entriesToSave.Add(new SupplierDebtHistory
                    {
                        TenantId = _tenantContext.CurrentTenantId,
                        SupplierId = supplier.Id,
                        BranchId = effectiveBranchId,
                        GoodsReceiptId = null,
                        TransactionDate = txDate.AddMilliseconds(idx),
                        DocType = docType,
                        DocNo = docNo,
                        Description = baseDescription,
                        Amount = unallocatedRemainder,
                        Direction = -1,
                        BalanceAfter = runningDebt,
                        CreatedByName = actorName,
                        IdempotencyKey = null,
                        PaymentMethod = normalizedPaymentMethod,
                        ReferenceNo = normalizedRefNo,
                        CreatedBy = actorId,
                        CreatedAt = nowUtc.AddMilliseconds(idx)
                    });
                }
            }
            else
            {
                var balanceAfter = currentDebt + (amount * command.Direction);
                entriesToSave.Add(new SupplierDebtHistory
                {
                    TenantId = _tenantContext.CurrentTenantId,
                    SupplierId = supplier.Id,
                    BranchId = effectiveBranchId,
                    TransactionDate = txDate,
                    DocType = docType,
                    DocNo = docNo,
                    Description = baseDescription,
                    Amount = amount,
                    Direction = command.Direction,
                    BalanceAfter = balanceAfter,
                    CreatedByName = actorName,
                    IdempotencyKey = idempotencyKey,
                    PaymentMethod = normalizedPaymentMethod,
                    ReferenceNo = normalizedRefNo,
                    CreatedBy = actorId,
                    CreatedAt = nowUtc
                });
            }

            var primaryEntry = entriesToSave[0];

            // Nếu chi trả nợ NCC bằng Tiền mặt hoặc Chuyển khoản -> đồng bộ ghi 1 phiếu chi tổng vào Sổ quỹ Cashbook
            if (docType == APDocType.PaymentVoucher
                && command.Direction == -1
                && _cashbookService != null
                && normalizedPaymentMethod is "CASH" or "BANK_TRANSFER"
                && effectiveBranchId.HasValue
                && effectiveBranchId.Value != Guid.Empty)
            {
                var account = await _cashbookService.ResolveDisbursementAccountAsync(
                    effectiveBranchId.Value,
                    normalizedPaymentMethod,
                    command.PaymentSourceAccountId,
                    token);

                await _cashbookService.DisburseCashAsync(
                    account.Id,
                    account.AccountType,
                    amount,
                    "SUPPLIER_AP_PAYMENT",
                    primaryEntry.Id,
                    primaryEntry.DocNo,
                    $"Thanh toán công nợ NCC {supplier.Name}: {baseDescription}",
                    token);
            }

            foreach (var entry in entriesToSave)
            {
                await _supplierRepository.AddDebtHistoryAsync(entry, token);
            }
            await _unitOfWork.SaveChangesAsync(token);

            var responseDto = MapToAPLedgerDto(entriesToSave[^1]);
            responseDto.Amount = amount;
            responseDto.Description = baseDescription;
            return responseDto;
        }, cancellationToken, System.Data.IsolationLevel.Serializable);
    }

    /// <summary>Lấy danh sách phiếu nhập hàng còn dư nợ thực tế của nhà cung cấp (đối soát trực tiếp theo GoodsReceiptId trên sổ công nợ).</summary>
    public async Task<List<SupplierOpenBillDto>> GetOpenBillsAsync(
        Guid supplierId,
        CancellationToken cancellationToken = default)
    {
        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(supplierId, cancellationToken);
        if (supplier == null || !SupplierAccess.CanViewSupplier(_tenantContext, supplier))
            throw new NotFoundException("Nhà cung cấp", supplierId);

        if (!SupplierAccess.IsStoreOwner(_tenantContext))
            return new List<SupplierOpenBillDto>();

        var effectiveBranchId = supplier.BranchId ?? BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, null);
        var completedReceipts = await _supplierRepository.GetCompletedReceiptsForOpenBillsAsync(
            supplierId,
            effectiveBranchId,
            cancellationToken);
        var histories = await _supplierRepository.GetDebtHistoriesForAgingAsync(
            supplierId,
            effectiveBranchId,
            cancellationToken);

        return ComputeOpenBills(completedReceipts, histories);
    }

    /// <summary>Lấy danh sách phiếu nhập hàng (GoodsReceipts) của nhà cung cấp có phân trang.</summary>
    public async Task<PagedResult<SupplierTransactionDto>> GetTransactionsAsync(
        Guid supplierId,
        int pageIndex = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(supplierId, cancellationToken);
        if (supplier == null || !SupplierAccess.CanViewSupplier(_tenantContext, supplier))
            throw new NotFoundException("Nhà cung cấp", supplierId);

        var safePage = Math.Max(1, pageIndex);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        var effectiveBranchId = supplier.BranchId ?? BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, null);

        var (items, totalCount) = await _supplierRepository.GetSupplierGoodsReceiptsPagedAsync(
            supplierId,
            effectiveBranchId,
            safePage,
            safeSize,
            cancellationToken);

        return new PagedResult<SupplierTransactionDto>
        {
            Items = items,
            Page = safePage,
            PageSize = safeSize,
            TotalItems = totalCount
        };
    }

    private static (decimal CurrentDebt, SupplierApAgingDto Aging) CalculateDebtAndAging(
        IReadOnlyList<SupplierDebtHistory> histories,
        DateTime nowUtc)
    {
        var currentDebt = histories.Sum(h => h.Amount * h.Direction);
        var aging = new SupplierApAgingDto { TotalDebt = currentDebt };

        if (currentDebt <= 0m)
            return (currentDebt, aging);

        // Phân bổ số dư nợ hiện tại theo FIFO (các khoản phát sinh tăng nợ gần nhất được coi là phần nợ còn chưa thanh toán)
        var remaining = currentDebt;
        foreach (var entry in histories.Where(h => h.Direction == 1))
        {
            if (remaining <= 0m) break;
            var portion = Math.Min(remaining, entry.Amount);
            var ageDays = (nowUtc.Date - entry.TransactionDate.Date).TotalDays;

            if (ageDays <= 30) aging.Current += portion;
            else if (ageDays <= 60) aging.Days1To30 += portion;
            else if (ageDays <= 90) aging.Days31To60 += portion;
            else if (ageDays <= 120) aging.Days61To90 += portion;
            else aging.Over90Days += portion;

            remaining -= portion;
        }

        if (remaining > 0m)
            aging.Current += remaining;

        aging.TotalOverdue = aging.Days1To30 + aging.Days31To60 + aging.Days61To90 + aging.Over90Days;
        return (currentDebt, aging);
    }

    /// <summary>
    /// Tính dư nợ thực tế của từng phiếu nhập đã hoàn thành (COMPLETED) bằng cách đối trừ trực tiếp các bút toán gắn GoodsReceiptId
    /// (nhập hàng, thanh toán ngay, trả hàng nhập, hoàn tiền đảo nợ, phiếu chi đã phân bổ), rồi mới áp khoản giảm nợ chung (không gắn phiếu) theo FIFO.
    /// </summary>
    private static List<SupplierOpenBillDto> ComputeOpenBills(
        IReadOnlyList<SupplierTransactionDto> completedReceipts,
        IReadOnlyList<SupplierDebtHistory> histories)
    {
        if (completedReceipts.Count == 0)
            return new List<SupplierOpenBillDto>();

        var currentDebt = histories.Sum(h => h.Amount * h.Direction);
        if (currentDebt <= 0m)
            return new List<SupplierOpenBillDto>();

        var receiptIds = completedReceipts.Select(r => r.Id).ToHashSet();
        var linkedNetByReceiptId = histories
            .Where(h => h.GoodsReceiptId.HasValue && receiptIds.Contains(h.GoodsReceiptId.Value))
            .GroupBy(h => h.GoodsReceiptId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount * x.Direction));

        decimal unallocatedCreditPool = 0m;
        var unlinkedNet = histories
            .Where(h => !h.GoodsReceiptId.HasValue || !receiptIds.Contains(h.GoodsReceiptId.Value))
            .Sum(h => h.Amount * h.Direction);
        if (unlinkedNet < 0m)
            unallocatedCreditPool += Math.Abs(unlinkedNet);

        var candidates = new List<(SupplierTransactionDto Receipt, decimal Due)>(completedReceipts.Count);
        foreach (var receipt in completedReceipts)
        {
            var rawDue = linkedNetByReceiptId.TryGetValue(receipt.Id, out var linkedNet)
                ? linkedNet
                : Math.Max(0m, receipt.GrandTotal - receipt.PaidAmount);

            if (rawDue > 0m)
            {
                candidates.Add((receipt, Math.Min(receipt.GrandTotal, rawDue)));
            }
            else if (rawDue < 0m)
            {
                unallocatedCreditPool += Math.Abs(rawDue);
            }
        }

        var result = new List<SupplierOpenBillDto>(candidates.Count);
        var remainingCredit = unallocatedCreditPool;

        foreach (var (receipt, rawDue) in candidates)
        {
            var creditApplied = Math.Min(rawDue, remainingCredit);
            remainingCredit = Math.Max(0m, remainingCredit - creditApplied);
            var remainingDue = Math.Round(Math.Max(0m, rawDue - creditApplied), 2, MidpointRounding.AwayFromZero);

            if (remainingDue <= 0m)
                continue;

            var totalAmount = Math.Round(Math.Max(0m, receipt.GrandTotal), 2, MidpointRounding.AwayFromZero);
            var previouslyPaid = Math.Round(Math.Max(0m, totalAmount - remainingDue), 2, MidpointRounding.AwayFromZero);

            result.Add(new SupplierOpenBillDto
            {
                GoodsReceiptId = receipt.Id,
                DocNo = receipt.Code,
                TransactionDate = receipt.CreatedAt,
                TotalAmount = totalAmount,
                PreviouslyPaid = previouslyPaid,
                RemainingDue = remainingDue
            });
        }

        return result;
    }

    private static APDocType ParseDocType(string? raw)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        if (string.Equals(trimmed, "ReturnAdjustment", StringComparison.OrdinalIgnoreCase))
            return APDocType.PurchaseReturn;

        if (Enum.TryParse<APDocType>(trimmed, ignoreCase: true, out var parsed) && Enum.IsDefined(typeof(APDocType), parsed))
            return parsed;

        throw new BusinessException("VALIDATION_ERROR", $"Loại chứng từ công nợ '{raw}' không hợp lệ.");
    }

    private static string ResolveDocTypeName(APDocType docType) => docType switch
    {
        APDocType.PurchaseInvoice => "Nhập hàng",
        APDocType.ServiceInvoice => "Dịch vụ",
        APDocType.PaymentVoucher => "Thanh toán",
        APDocType.PurchaseReturn => "Trả hàng nhập",
        APDocType.PurchaseInvoiceReversal => "Hủy phiếu nhập",
        APDocType.PaymentReversal => "Hoàn tiền / Đảo thanh toán",
        _ => docType.ToString()
    };

    private static string? NormalizePaymentMethod(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var normalized = raw.Trim().ToUpperInvariant();
        return normalized == "BANK" ? "BANK_TRANSFER" : normalized;
    }

    private static SupplierAPLedgerDto MapToAPLedgerDto(SupplierDebtHistory h) => new()
    {
        Id = h.Id,
        SupplierId = h.SupplierId,
        BranchId = h.BranchId,
        GoodsReceiptId = h.GoodsReceiptId,
        TransactionDate = h.TransactionDate,
        DocType = h.DocType.ToString(),
        DocTypeName = ResolveDocTypeName(h.DocType),
        DocNo = h.DocNo,
        Description = h.Description,
        Amount = h.Amount,
        Direction = h.Direction,
        BalanceAfter = h.BalanceAfter,
        CreatedByName = h.CreatedByName,
        IdempotencyKey = h.IdempotencyKey,
        PaymentMethod = h.PaymentMethod,
        ReferenceNo = h.ReferenceNo,
        CreatedAt = h.CreatedAt
    };

    /// <summary>Trùng SĐT chỉ bị chặn trong chi nhánh của hồ sơ; sửa chính NCC không bị tính là trùng.</summary>
    private async Task EnsureUniquePhoneAsync(string phone, Guid? branchId, Guid? excludeId, CancellationToken cancellationToken)
    {
        if (await _supplierRepository.ExistsByPhoneAsync(phone, branchId, excludeId, cancellationToken))
            throw new BusinessException("DUPLICATE_SUPPLIER_PHONE", "Số điện thoại đã được sử dụng bởi nhà cung cấp khác trong chi nhánh này.");
    }

    /// <summary>Chạy FluentValidation và báo lỗi nghiệp vụ VALIDATION_ERROR bằng thông báo đầu tiên nếu dữ liệu sai.</summary>
    private static async Task ValidateCommandAsync<T>(
        FluentValidation.IValidator<T> validator,
        T command,
        CancellationToken cancellationToken)
    {
        var result = await validator.ValidateAsync(command, cancellationToken);
        if (!result.IsValid)
        {
            throw new BusinessException("VALIDATION_ERROR", result.Errors.First().ErrorMessage);
        }
    }
}
