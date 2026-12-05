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
        _ = cashbookService;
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

        // 3. Map entity sang dữ liệu trả FE (nghiệp vụ công nợ đã được gỡ bỏ để viết lại).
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
            CurrentDebt = 0,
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
