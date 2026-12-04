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
    private readonly ISupplierRepository _supplierRepository; // Truy vấn và cập nhật dữ liệu nhà cung cấp, lịch sử công nợ.
    private readonly IUnitOfWork _unitOfWork; // Lưu thay đổi và quản lý transaction cho các thao tác liên quan.
    private readonly ITenantContext _tenantContext; // Tenant, tài khoản, role và chi nhánh của người đang đăng nhập.
    private readonly ICashbookService? _cashbookService; // Ghi phiếu chi vào sổ quỹ khi thanh toán công nợ.
    private readonly IEmailService? _emailService; // Gửi thông báo thanh toán sau khi lưu giao dịch thành công.
    private readonly IUserRepository? _userRepository; // Tra cứu tên hiển thị của người ghi nhận giao dịch.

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
        _emailService = emailService;
        _userRepository = userRepository;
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

        // 3. Chỉ Owner/Admin được xem công nợ; nạp lịch sử chung cho các NCC trên trang.
        var canSeeDebt = SupplierAccess.IsStoreOwner(_tenantContext);
        var ledgers = canSeeDebt
            ? await _supplierRepository.GetLedgersForSuppliersAsync(items.Select(s => s.Id).ToArray(), cancellationToken)
            : Array.Empty<SupplierDebtHistory>();
        // Gom lịch sử theo SupplierId để tính riêng số dư của từng nhà cung cấp.
        var ledgersBySupplier = ledgers.ToLookup(l => l.SupplierId);
        // 4. Map entity sang dữ liệu trả FE; số công nợ được tính từ lịch sử, không lấy từ cột Supplier.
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
            CurrentDebt = canSeeDebt ? ledgersBySupplier[s.Id].Sum(l => l.Amount * l.Direction) : 0,
            OverdueDebt = canSeeDebt ? CalculateAgingFromLinkedReceipts(ledgersBySupplier[s.Id]).TotalOverdue : 0,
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
        if (!SupplierAccess.IsStoreOwner(_tenantContext))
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

    /// <summary>Lấy sổ công nợ theo thời gian, loại chứng từ và phân trang; bổ sung tên người tạo nếu có.</summary>
    public async Task<PagedResult<SupplierAPLedgerDto>> GetAPLedgerAsync(
        Guid supplierId,
        DateTime? fromDate,
        DateTime? toDate,
        int pageIndex = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default,
        APDocType? docType = null)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        var supplier = await _supplierRepository.GetByIdAsync(supplierId, cancellationToken);
        if (supplier == null) throw new NotFoundException("Nhà cung cấp", supplierId);

        var (items, totalCount) = await _supplierRepository.GetPagedLedgerAsync(
            supplierId, fromDate, toDate, pageIndex, pageSize, cancellationToken, docType);

        var dtos = items.Select(MapLedgerDto).ToList();

        if (_userRepository != null && dtos.Count > 0)
        {
            var candidateIds = dtos
                .Select(d => d.CreatedByName?.Trim())
                .Where(n => !string.IsNullOrWhiteSpace(n) && (
                    Guid.TryParse(n, out _)
                    || n!.StartsWith("usr_", StringComparison.OrdinalIgnoreCase)
                    || n.StartsWith("user-", StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (candidateIds.Count > 0)
            {
                var users = await _userRepository.FindAsync(u => candidateIds.Contains(u.Id), cancellationToken);
                var nameById = users
                    .GroupBy(u => u.Id, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(
                        g => g.Key,
                        g =>
                        {
                            var u = g.First();
                            if (!string.IsNullOrWhiteSpace(u.FullName)) return u.FullName.Trim();
                            if (!string.IsNullOrWhiteSpace(u.UserName)) return u.UserName.Trim();
                            return string.IsNullOrWhiteSpace(u.Email) ? u.Id : u.Email.Trim();
                        },
                        StringComparer.OrdinalIgnoreCase);

                for (var i = 0; i < dtos.Count; i++)
                {
                    var key = dtos[i].CreatedByName?.Trim();
                    if (!string.IsNullOrWhiteSpace(key) && nameById.TryGetValue(key, out var fullName))
                    {
                        dtos[i].CreatedByName = fullName;
                    }
                }
            }
        }

        return new PagedResult<SupplierAPLedgerDto>
        {
            Items = dtos,
            Page = pageIndex,
            PageSize = pageSize,
            TotalItems = totalCount
        };
    }

    /// <summary>Kiểm tra quyền, chống ghi trùng và trả vượt nợ; lưu lịch sử, ghi sổ quỹ khi cần và gửi email sau giao dịch.</summary>
    public async Task<SupplierAPLedgerDto> RecordAPTransactionAsync(RecordAPTransactionCommand command, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        await ValidateCommandAsync(new RecordAPTransactionCommandValidator(), command, cancellationToken);

        if (!string.IsNullOrWhiteSpace(command.IdempotencyKey))
        {
            var existingLedger = await _supplierRepository.GetLedgerByIdempotencyKeyAsync(command.IdempotencyKey, cancellationToken);
            if (existingLedger != null)
            {
                if (existingLedger.SupplierId != command.SupplierId)
                    throw new BusinessException("IDEMPOTENCY_CONFLICT", "Khóa giao dịch đã được dùng cho nhà cung cấp khác.");
                return MapLedgerDto(existingLedger);
            }
        }

        string? notifyEmail = null;
        string notifySupplierName = string.Empty;

        var result = await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var supplier = await _supplierRepository.GetByIdAsync(command.SupplierId, token);
            if (supplier == null)
            {
                throw new NotFoundException("Nhà cung cấp", command.SupplierId);
            }

            if (!supplier.BranchId.HasValue)
                throw new BusinessException("SUPPLIER_BRANCH_REQUIRED", "Cần phân chi nhánh cho hồ sơ NCC trước khi ghi công nợ.");

            notifyEmail = supplier.Email;
            notifySupplierName = supplier.Name;

            var persistedLedgers = await _supplierRepository.GetAllLedgersForSupplierAsync(supplier.Id, token);
            var currentDebt = persistedLedgers.Sum(l => l.Amount * l.Direction);

            if (command.Direction == -1 && command.DocType == APDocType.PaymentVoucher)
            {
                if (currentDebt <= 0)
                {
                    throw new BusinessException("AP_NO_DEBT", "Nhà cung cấp không còn dư nợ để thanh toán.");
                }

                if (command.Amount > currentDebt)
                {
                    throw new BusinessException(
                        "AP_OVERPAY",
                        $"Số tiền thanh toán ({command.Amount:N0}) vượt dư nợ hiện tại ({currentDebt:N0}).");
                }
            }

            var docNo = command.DocNo?.Trim() ?? string.Empty;
            if (command.DocType == APDocType.PaymentVoucher && string.IsNullOrWhiteSpace(docNo))
            {
                docNo = await GeneratePaymentDocNoAsync(token);
            }

            var paymentMethod = string.IsNullOrWhiteSpace(command.PaymentMethod)
                ? null
                : command.PaymentMethod.Trim().ToUpperInvariant();

            decimal delta = command.Direction == 1 ? command.Amount : -command.Amount;
            decimal newDebt = currentDebt + delta;

            var resolvedCreatorName = command.CreatedByName?.Trim();
            if (string.IsNullOrWhiteSpace(resolvedCreatorName)
                || string.Equals(resolvedCreatorName, "Hệ thống", StringComparison.OrdinalIgnoreCase)
                || Guid.TryParse(resolvedCreatorName, out _))
            {
                resolvedCreatorName = await ResolveCurrentActorDisplayNameAsync(token);
            }

            var ledger = new SupplierDebtHistory
            {
                SupplierId = command.SupplierId,
                BranchId = supplier.BranchId,
                GoodsReceiptId = command.GoodsReceiptId,
                TransactionDate = command.TransactionDate ?? DateTime.UtcNow,
                DocType = command.DocType,
                DocNo = docNo,
                Description = command.Description,
                Amount = command.Amount,
                Direction = command.Direction,
                BalanceAfter = newDebt,
                CreatedBy = _tenantContext.CurrentUserId != Guid.Empty ? _tenantContext.CurrentUserId : null,
                CreatedByName = resolvedCreatorName,
                IdempotencyKey = command.IdempotencyKey,
                PaymentMethod = paymentMethod,
                ReferenceNo = string.IsNullOrWhiteSpace(command.ReferenceNo) ? null : command.ReferenceNo.Trim()
            };

            await _supplierRepository.AddLedgerAsync(ledger, token);
            await _unitOfWork.SaveChangesAsync(token);

            var shouldPostCashbook =
                command.DocType == APDocType.PaymentVoucher &&
                command.Direction == -1 &&
                command.PaymentSourceAccountId.HasValue &&
                command.PaymentSourceType.HasValue &&
                paymentMethod is "CASH" or "BANK_TRANSFER";

            if (shouldPostCashbook)
            {
                if (_cashbookService == null)
                {
                    throw new BusinessException(
                        "CASHBOOK_UNAVAILABLE",
                        "Không thể ghi phiếu chi sổ quỹ vì dịch vụ quỹ chưa sẵn sàng. Vui lòng thử lại.");
                }

                var desc = string.IsNullOrWhiteSpace(command.Description)
                    ? $"Thanh toán công nợ NCC {supplier.Name}"
                    : command.Description.Trim();
                var reference = string.IsNullOrWhiteSpace(ledger.ReferenceNo)
                    ? ledger.DocNo
                    : ledger.ReferenceNo!;

                await _cashbookService.DisburseCashAsync(
                    command.PaymentSourceAccountId!.Value,
                    command.PaymentSourceType!.Value,
                    command.Amount,
                    "SUPPLIER_PAYMENT",
                    ledger.Id,
                    reference,
                    desc,
                    token);
            }

            return MapLedgerDto(ledger);
        }, cancellationToken, System.Data.IsolationLevel.Serializable);

        if (_emailService != null
            && command.DocType == APDocType.PaymentVoucher
            && command.Direction == -1
            && !string.IsNullOrWhiteSpace(notifyEmail))
        {
            var methodLabel = result.PaymentMethod switch
            {
                "BANK_TRANSFER" => "Chuyển khoản ngân hàng",
                "CASH" => "Tiền mặt",
                _ => "Thanh toán công nợ"
            };
            try
            {
                await _emailService.SendSupplierPaymentNotificationAsync(
                    toEmail: notifyEmail!,
                    supplierName: notifySupplierName,
                    docNo: result.DocNo,
                    paidAmount: result.Amount,
                    remainingDebt: result.BalanceAfter,
                    paymentMethodLabel: methodLabel,
                    referenceNo: result.ReferenceNo,
                    description: result.Description,
                    paidAtUtc: result.TransactionDate,
                    cancellationToken: cancellationToken);
            }
            catch
            {
                // Best-effort email notification
            }
        }

        return result;
    }

    /// <summary>Sinh mã phiếu thanh toán theo ngày UTC và số phiếu đã có cùng tiền tố.</summary>
    private async Task<string> GeneratePaymentDocNoAsync(CancellationToken cancellationToken)
    {
        var prefix = $"PAY-{DateTime.UtcNow:yyyyMMdd}-";
        var count = await _supplierRepository.CountLedgersByDocNoPrefixAsync(prefix, cancellationToken);
        return $"{prefix}{(count + 1):D4}";
    }

    /// <summary>Chuyển một entity lịch sử công nợ thành DTO trả cho FE.</summary>
    private static SupplierAPLedgerDto MapLedgerDto(SupplierDebtHistory ledger) => new()
    {
        Id = ledger.Id,
        SupplierId = ledger.SupplierId,
        GoodsReceiptId = ledger.GoodsReceiptId,
        TransactionDate = ledger.TransactionDate,
        DocType = ledger.DocType,
        DocNo = ledger.DocNo,
        Description = ledger.Description,
        Amount = ledger.Amount,
        Direction = ledger.Direction,
        BalanceAfter = ledger.BalanceAfter,
        CreatedByName = ledger.CreatedByName,
        IdempotencyKey = ledger.IdempotencyKey,
        PaymentMethod = ledger.PaymentMethod,
        ReferenceNo = ledger.ReferenceNo,
        CreatedAt = ledger.CreatedAt
    };

    /// <summary>Tính tổng dư nợ và tuổi nợ từ lịch sử; không ghi số dư trở lại bảng Suppliers.</summary>
    public async Task<SupplierApSummaryDto> GetApSummaryAsync(Guid supplierId, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        var supplier = await _supplierRepository.GetByIdAsync(supplierId, cancellationToken);
        if (supplier == null)
        {
            throw new NotFoundException("Nhà cung cấp", supplierId);
        }

        var ledgers = await _supplierRepository.GetAllLedgersForSupplierAsync(supplier.Id, cancellationToken);
        var aging = await ComputeAgingForSupplierAsync(supplier.Id, ledgers, cancellationToken);
        return new SupplierApSummaryDto
        {
            SupplierId = supplier.Id,
            CurrentDebt = ledgers.Sum(l => l.Amount * l.Direction),
            OverdueDebt = aging.TotalOverdue,
            OpenPurchaseOrderCount = 0,
            Aging = aging
        };
    }

    /// <summary>Lấy ngày đến hạn từ phiếu nhập hoàn tất và tính các nhóm tuổi nợ cho một NCC.</summary>
    private async Task<SupplierApAgingDto> ComputeAgingForSupplierAsync(
        Guid supplierId,
        IReadOnlyList<SupplierDebtHistory> ledgers,
        CancellationToken cancellationToken)
    {
        var codes = ledgers.Where(l => l.Direction == 1 && l.DocType == APDocType.PurchaseInvoice)
            .Select(l => l.DocNo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var dueDates = await _supplierRepository.GetConfirmedGrnDueDatesByCodesAsync(supplierId, codes, cancellationToken);
        return CalculateAgingBuckets(ledgers.Sum(l => l.Amount * l.Direction), ledgers, dueDates, DateTime.UtcNow.Date);
    }

    /// <summary>Tính tuổi nợ từ lịch sử đã nạp kèm phiếu nhập, dùng khi trả danh sách NCC.</summary>
    private static SupplierApAgingDto CalculateAgingFromLinkedReceipts(IEnumerable<SupplierDebtHistory> entries)
    {
        var ledgers = entries.ToList();
        var dueDates = ledgers.Where(l => l.GoodsReceipt != null && l.GoodsReceipt.Status == "COMPLETED")
            .GroupBy(l => l.DocNo, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().GoodsReceipt!.PaymentDueDate, StringComparer.OrdinalIgnoreCase);
        return CalculateAgingBuckets(ledgers.Sum(l => l.Amount * l.Direction), ledgers, dueDates, DateTime.UtcNow.Date);
    }

    /// <summary>Phân bổ thanh toán vào khoản nợ cũ trước theo FIFO rồi chia phần còn lại theo ngày đến hạn; không có hạn thì chưa quá hạn.</summary>
    internal static SupplierApAgingDto CalculateAgingBuckets(
        decimal currentDebt,
        IEnumerable<SupplierDebtHistory> ledgers,
        IReadOnlyDictionary<string, DateTime?> grnDueDates,
        DateTime asOfDateUtc)
    {
        if (currentDebt <= 0)
        {
            return new SupplierApAgingDto();
        }

        var ordered = ledgers
            .OrderBy(l => l.TransactionDate)
            .ThenBy(l => l.CreatedAt)
            .ToList();

        var openLiabilities = new List<(DateTime? DueDate, decimal Remaining)>();

        foreach (var entry in ordered)
        {
            if (entry.Amount <= 0) continue;

            if (entry.Direction == 1)
            {
                DateTime? dueDate;
                if (entry.DocType == APDocType.PurchaseInvoice &&
                    grnDueDates.TryGetValue(entry.DocNo, out var grnDue) &&
                    grnDue.HasValue)
                {
                    dueDate = grnDue.Value.Date;
                }
                else
                {
                    dueDate = null; // Không có ngày đến hạn: chưa xác định quá hạn.
                }

                openLiabilities.Add((dueDate, entry.Amount));
            }
            else if (entry.Direction == -1)
            {
                var toSettle = entry.Amount;
                for (var i = 0; i < openLiabilities.Count && toSettle > 0; i++)
                {
                    var item = openLiabilities[i];
                    if (item.Remaining <= 0) continue;

                    var applied = Math.Min(item.Remaining, toSettle);
                    openLiabilities[i] = (item.DueDate, item.Remaining - applied);
                    toSettle -= applied;
                }
            }
        }

        var aging = new SupplierApAgingDto();
        var allocated = 0m;
        var today = asOfDateUtc.Date;

        foreach (var (dueDate, remaining) in openLiabilities)
        {
            if (remaining <= 0) continue;

            var daysOverdue = dueDate.HasValue ? (today - dueDate.Value).Days : 0;
            if (daysOverdue <= 0) aging.Current += remaining;
            else if (daysOverdue <= 30) aging.Days1To30 += remaining;
            else if (daysOverdue <= 60) aging.Days31To60 += remaining;
            else if (daysOverdue <= 90) aging.Days61To90 += remaining;
            else aging.Over90Days += remaining;

            allocated += remaining;
        }

        var residual = currentDebt - allocated;
        if (residual > 0)
        {
            aging.Current += residual;
        }

        return aging;
    }


    /// <summary>Map hồ sơ sang DTO chi tiết và tính công nợ từ lịch sử nếu người dùng được phép xem.</summary>
    private async Task<SupplierDetailDto> MapToDetailDtoAsync(Supplier s, CancellationToken cancellationToken)
    {
        var ledgers = SupplierAccess.IsStoreOwner(_tenantContext)
            ? await _supplierRepository.GetAllLedgersForSupplierAsync(s.Id, cancellationToken)
            : Array.Empty<SupplierDebtHistory>();
        var aging = await ComputeAgingForSupplierAsync(s.Id, ledgers, cancellationToken);
        return new SupplierDetailDto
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
            CurrentDebt = ledgers.Sum(l => l.Amount * l.Direction),
            OverdueDebt = aging.TotalOverdue,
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
        };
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

    /// <summary>Kiểm tra quyền xem rồi lấy lịch sử nhập hàng; nhân viên chỉ xem chi nhánh được phân quyền.</summary>
    public async Task<PagedResult<SupplierTransactionDto>> GetTransactionsAsync(Guid supplierId, int pageIndex = 1, int pageSize = 20, CancellationToken cancellationToken = default)
    {
        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(supplierId, cancellationToken);
        if (supplier == null || !SupplierAccess.CanViewSupplier(_tenantContext, supplier))
        {
            throw new NotFoundException("Nhà cung cấp", supplierId);
        }

        var effectiveBranchId = supplier.BranchId;
        if (!effectiveBranchId.HasValue)
            throw new BusinessException("SUPPLIER_BRANCH_REQUIRED", "Hồ sơ NCC cũ cần được phân chi nhánh trước khi xem giao dịch.");

        var (items, totalCount) = await _supplierRepository.GetPagedTransactionsAsync(
            supplierId,
            effectiveBranchId,
            pageIndex,
            pageSize,
            cancellationToken);

        return new PagedResult<SupplierTransactionDto>
        {
            Items = items,
            Page = Math.Max(1, pageIndex),
            PageSize = Math.Clamp(pageSize, 1, 100),
            TotalItems = totalCount
        };
    }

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

    /// <summary>Tìm tên người thao tác từ tài khoản hoặc ngữ cảnh đăng nhập, cuối cùng dùng tên Hệ thống.</summary>
    private async Task<string> ResolveCurrentActorDisplayNameAsync(CancellationToken cancellationToken)
    {
        if (_userRepository != null)
        {
            var rawId = _tenantContext.CurrentRawUserId?.Trim();
            if (!string.IsNullOrWhiteSpace(rawId))
            {
                var user = await _userRepository.GetByIdAsync(rawId, cancellationToken);
                if (!string.IsNullOrWhiteSpace(user?.FullName))
                    return user.FullName.Trim();
            }

            if (_tenantContext.CurrentUserId != Guid.Empty)
            {
                var guidId = _tenantContext.CurrentUserId.ToString();
                if (!string.Equals(guidId, rawId, StringComparison.OrdinalIgnoreCase))
                {
                    var user = await _userRepository.GetByIdAsync(guidId, cancellationToken);
                    if (!string.IsNullOrWhiteSpace(user?.FullName))
                        return user.FullName.Trim();
                }
            }
        }

        var ctxName = _tenantContext.CurrentUserName?.Trim();
        if (!string.IsNullOrWhiteSpace(ctxName) && !Guid.TryParse(ctxName, out _))
            return ctxName;

        return "Hệ thống";
    }
}
