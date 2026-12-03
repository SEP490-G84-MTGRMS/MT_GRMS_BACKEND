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
    private readonly ISupplierRepository _supplierRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly ICashbookService? _cashbookService;
    private readonly IEmailService? _emailService;
    private readonly IUserRepository? _userRepository;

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

    public async Task<PagedResult<SupplierSummaryDto>> GetSuppliersAsync(SupplierQueryFilter filter, CancellationToken cancellationToken = default)
    {
        var (items, totalCount) = await _supplierRepository.GetPagedListAsync(
            filter.SearchTerm,
            filter.SupplierType,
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
            cancellationToken);

        var canSeeDebt = SupplierAccess.IsStoreOwner(_tenantContext);
        var dtos = items.Select(s => new SupplierSummaryDto
        {
            Id = s.Id,
            Code = s.Code,
            Name = s.Name,
            SupplierType = s.SupplierType,
            Phone = s.Phone,
            ContactPerson = s.ContactPerson,
            TaxCode = s.TaxCode,
            Email = s.Email,
            Status = s.Status,
            PaymentTermDays = s.PaymentTermDays,
            CreditLimit = s.CreditLimit,
            CurrentDebt = canSeeDebt ? s.CurrentDebt : 0,
            OverdueDebt = canSeeDebt ? s.OverdueDebt : 0,
            LinkedCustomerId = Guid.TryParse(s.LinkedCustomerId, out var lcid) ? lcid : null,
            Address = s.Address,
            Notes = s.Notes,
            CompanyName = s.CompanyName,
            InvoiceAddress = s.InvoiceAddress,
            BankName = s.BankName,
            BankAccountNumber = s.BankAccount,
            BankAccountHolder = s.AccountHolder,
            CreatedAt = s.CreatedAt
        }).ToList();

        return new PagedResult<SupplierSummaryDto>
        {
            Items = dtos,
            Page = filter.PageIndex,
            PageSize = filter.PageSize,
            TotalItems = totalCount
        };
    }

    public async Task<SupplierDetailDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(id, cancellationToken);
        if (supplier == null) return null;
        if (!SupplierAccess.CanViewSupplier(_tenantContext, supplier)) return null;

        var dto = MapToDetailDto(supplier);
        if (!SupplierAccess.IsStoreOwner(_tenantContext))
        {
            dto.CurrentDebt = 0;
            dto.OverdueDebt = 0;
        }

        return dto;
    }

    public async Task<SupplierDetailDto> CreateSupplierAsync(CreateSupplierCommand command, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        await ValidateCommandAsync(new CreateSupplierCommandValidator(), command, cancellationToken);

        var code = command.Code?.Trim();
        if (string.IsNullOrWhiteSpace(code))
        {
            var datePart = DateTime.UtcNow.ToString("yyyyMMdd");
            var countToday = await _supplierRepository.CountTodayAsync(cancellationToken);
            code = $"SUP-{datePart}-{(countToday + 1):D4}";
        }

        var exists = await _supplierRepository.ExistsByCodeAsync(code, cancellationToken);
        if (exists)
        {
            throw new BusinessException("DUPLICATE_SUPPLIER_CODE", $"Mã nhà cung cấp '{code}' đã tồn tại trong hệ thống.");
        }

        var taxCode = command.TaxCode?.Trim();
        if (!string.IsNullOrWhiteSpace(taxCode)
            && await _supplierRepository.ExistsByTaxCodeAsync(taxCode, null, cancellationToken))
        {
            throw new BusinessException("DUPLICATE_TAX_CODE", $"Mã số thuế '{taxCode}' đã tồn tại cho một nhà cung cấp khác trong hệ thống.");
        }

        var supplier = new Supplier
        {
            Code = code,
            Name = command.Name.Trim(),
            SupplierType = command.SupplierType,
            TaxCode = taxCode,
            Phone = command.Phone.Trim(),
            Email = command.Email?.Trim(),
            Address = command.Address?.Trim(),
            Ward = command.Ward?.Trim(),
            District = command.District?.Trim(),
            Province = command.Province?.Trim(),
            ContactPerson = command.ContactPerson?.Trim() ?? string.Empty,
            ContactPhone = command.ContactPhone?.Trim(),
            PaymentTermDays = command.PaymentTermDays,
            CreditLimit = command.CreditLimit,
            CurrentDebt = 0,
            Status = command.Status,
            BankName = command.BankName?.Trim(),
            BankAccount = command.BankAccountNumber?.Trim(),
            AccountHolder = command.BankAccountHolder?.Trim(),
            Notes = command.Notes?.Trim(),
            LinkedCustomerId = command.LinkedCustomerId?.ToString()
        };

        await _supplierRepository.AddAsync(supplier, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToDetailDto(supplier);
    }

    public async Task<SupplierDetailDto> UpdateSupplierAsync(Guid id, UpdateSupplierCommand command, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        await ValidateCommandAsync(new UpdateSupplierCommandValidator(), command, cancellationToken);

        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(id, cancellationToken);
        if (supplier == null)
        {
            throw new NotFoundException("Nhà cung cấp", id);
        }

        if (supplier.SupplierType != command.SupplierType)
        {
            if ((supplier.SupplierType == SupplierType.Both || supplier.SupplierType == SupplierType.Service) && command.SupplierType == SupplierType.Goods)
            {
                var hasServiceInvoice = await _supplierRepository.HasLedgerTransactionsAsync(id, APDocType.ServiceInvoice, cancellationToken);
                if (hasServiceInvoice)
                {
                    throw new BusinessException("INVALID_SUPPLIER_TYPE_NARROWING", "BR-S07: Cannot narrow supplier type when historical service transactions exist.");
                }
            }

            if ((supplier.SupplierType == SupplierType.Both || supplier.SupplierType == SupplierType.Goods) && command.SupplierType == SupplierType.Service)
            {
                var hasPurchaseInvoice = await _supplierRepository.HasLedgerTransactionsAsync(id, APDocType.PurchaseInvoice, cancellationToken);
                if (hasPurchaseInvoice)
                {
                    throw new BusinessException("INVALID_SUPPLIER_TYPE_NARROWING", "BR-S07: Cannot narrow supplier type when historical purchase invoice transactions exist.");
                }
            }
        }

        var normalizedTaxCode = command.TaxCode?.Trim();
        if (!string.IsNullOrWhiteSpace(normalizedTaxCode)
            && await _supplierRepository.ExistsByTaxCodeAsync(normalizedTaxCode, id, cancellationToken))
        {
            throw new BusinessException("DUPLICATE_TAX_CODE", $"Mã số thuế '{normalizedTaxCode}' đã tồn tại cho một nhà cung cấp khác trong hệ thống.");
        }

        supplier.Name = command.Name.Trim();
        supplier.SupplierType = command.SupplierType;
        supplier.TaxCode = normalizedTaxCode;
        supplier.Phone = command.Phone.Trim();
        supplier.Email = command.Email?.Trim();
        supplier.Address = command.Address?.Trim();
        supplier.Ward = command.Ward?.Trim();
        supplier.District = command.District?.Trim();
        supplier.Province = command.Province?.Trim();
        supplier.ContactPerson = command.ContactPerson?.Trim() ?? string.Empty;
        supplier.ContactPhone = command.ContactPhone?.Trim();
        supplier.PaymentTermDays = command.PaymentTermDays;
        supplier.CreditLimit = command.CreditLimit;
        supplier.BankName = command.BankName?.Trim();
        supplier.BankAccount = command.BankAccountNumber?.Trim();
        supplier.AccountHolder = command.BankAccountHolder?.Trim();
        supplier.CompanyName = command.CompanyName?.Trim();
        supplier.InvoiceAddress = command.InvoiceAddress?.Trim();
        supplier.Notes = command.Notes?.Trim();
        supplier.LinkedCustomerId = command.LinkedCustomerId?.ToString();
        if (command.Status.HasValue)
        {
            supplier.Status = command.Status.Value;
        }

        _supplierRepository.Update(supplier);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToDetailDto(supplier);
    }

    public async Task<SupplierDetailDto> UpdateBasicSupplierAsync(Guid id, UpdateBasicSupplierCommand command, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        await ValidateCommandAsync(new UpdateBasicSupplierCommandValidator(), command, cancellationToken);

        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(id, cancellationToken);
        if (supplier == null)
        {
            throw new NotFoundException("Nhà cung cấp", id);
        }

        supplier.Name = command.Name.Trim();
        supplier.ContactPerson = command.ContactPerson?.Trim() ?? string.Empty;
        supplier.Phone = command.Phone.Trim();
        supplier.Status = command.Status;
        if (command.Email != null)
        {
            supplier.Email = string.IsNullOrWhiteSpace(command.Email) ? null : command.Email.Trim();
        }
        if (command.TaxCode != null)
        {
            var trimmedTax = command.TaxCode.Trim();
            if (!string.IsNullOrWhiteSpace(trimmedTax)
                && await _supplierRepository.ExistsByTaxCodeAsync(trimmedTax, id, cancellationToken))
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

        return MapToDetailDto(supplier);
    }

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

        return MapToDetailDto(supplier);
    }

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

        return MapToDetailDto(supplier);
    }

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

        return MapToDetailDto(supplier);
    }

    public async Task DeleteSupplierAsync(Guid id, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        var supplier = await _supplierRepository.GetByIdAsync(id, cancellationToken);
        if (supplier == null)
        {
            throw new NotFoundException("Nhà cung cấp", id);
        }

        var (_, ledgerCount) = await _supplierRepository.GetPagedLedgerAsync(id, null, null, 1, 1, cancellationToken);
        if (supplier.CurrentDebt > 0 || ledgerCount > 0)
        {
            throw new BusinessException("SUPPLIER_HAS_HISTORY", "Không thể xóa nhà cung cấp đã có lịch sử giao dịch hoặc công nợ.");
        }

        _supplierRepository.Delete(supplier);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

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

    public async Task<SupplierAPLedgerDto> RecordAPTransactionAsync(RecordAPTransactionCommand command, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        await ValidateCommandAsync(new RecordAPTransactionCommandValidator(), command, cancellationToken);

        if (!string.IsNullOrWhiteSpace(command.IdempotencyKey))
        {
            var existingLedger = await _supplierRepository.GetLedgerByIdempotencyKeyAsync(command.IdempotencyKey, cancellationToken);
            if (existingLedger != null)
            {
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

            notifyEmail = supplier.Email;
            notifySupplierName = supplier.Name;

            if (command.Direction == -1 && command.DocType == APDocType.PaymentVoucher)
            {
                if (supplier.CurrentDebt <= 0)
                {
                    throw new BusinessException("AP_NO_DEBT", "Nhà cung cấp không còn dư nợ để thanh toán.");
                }

                if (command.Amount > supplier.CurrentDebt)
                {
                    throw new BusinessException(
                        "AP_OVERPAY",
                        $"Số tiền thanh toán ({command.Amount:N0}) vượt dư nợ hiện tại ({supplier.CurrentDebt:N0}).");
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
            decimal newDebt = supplier.CurrentDebt + delta;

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

            supplier.CurrentDebt = newDebt;

            await _supplierRepository.AddLedgerAsync(ledger, token);
            var updatedAging = await ComputeAgingForSupplierAsync(supplier, ledger, token);
            supplier.OverdueDebt = updatedAging.TotalOverdue;
            _supplierRepository.Update(supplier);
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
        }, cancellationToken);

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

    private async Task<string> GeneratePaymentDocNoAsync(CancellationToken cancellationToken)
    {
        var prefix = $"PAY-{DateTime.UtcNow:yyyyMMdd}-";
        var count = await _supplierRepository.CountLedgersByDocNoPrefixAsync(prefix, cancellationToken);
        return $"{prefix}{(count + 1):D4}";
    }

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

    public async Task<SupplierApSummaryDto> GetApSummaryAsync(Guid supplierId, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        var supplier = await _supplierRepository.GetByIdAsync(supplierId, cancellationToken);
        if (supplier == null)
        {
            throw new NotFoundException("Nhà cung cấp", supplierId);
        }

        var aging = await ComputeAgingForSupplierAsync(supplier, pendingLedger: null, cancellationToken);
        if (supplier.OverdueDebt != aging.TotalOverdue)
        {
            supplier.OverdueDebt = aging.TotalOverdue;
            _supplierRepository.Update(supplier);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return new SupplierApSummaryDto
        {
            SupplierId = supplier.Id,
            CurrentDebt = supplier.CurrentDebt,
            OverdueDebt = aging.TotalOverdue,
            CreditLimit = supplier.CreditLimit,
            PaymentTermDays = supplier.PaymentTermDays,
            OpenPurchaseOrderCount = 0,
            Aging = aging
        };
    }

    private async Task<SupplierApAgingDto> ComputeAgingForSupplierAsync(
        Supplier supplier,
        SupplierDebtHistory? pendingLedger,
        CancellationToken cancellationToken)
    {
        if (supplier.CurrentDebt <= 0)
        {
            return new SupplierApAgingDto();
        }

        var persistedLedgers = await _supplierRepository.GetAllLedgersForSupplierAsync(supplier.Id, cancellationToken);
        var allLedgers = persistedLedgers.ToList();
        if (pendingLedger != null && allLedgers.All(l => l.Id != pendingLedger.Id))
        {
            allLedgers.Add(pendingLedger);
        }

        if (allLedgers.Count == 0)
        {
            var clampedOverdue = Math.Clamp(supplier.OverdueDebt, 0m, supplier.CurrentDebt);
            return new SupplierApAgingDto
            {
                Current = supplier.CurrentDebt - clampedOverdue,
                Days1To30 = clampedOverdue
            };
        }

        var grnCodes = allLedgers
            .Where(l => l.Direction == 1 && l.DocType == APDocType.PurchaseInvoice && !string.IsNullOrWhiteSpace(l.DocNo))
            .Select(l => l.DocNo)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var dueDatesByCode = grnCodes.Count > 0
            ? await _supplierRepository.GetConfirmedGrnDueDatesByCodesAsync(supplier.Id, grnCodes, cancellationToken)
            : new Dictionary<string, DateTime?>();

        return CalculateAgingBuckets(
            supplier.CurrentDebt,
            supplier.PaymentTermDays,
            allLedgers,
            dueDatesByCode,
            DateTime.UtcNow.Date);
    }

    internal static SupplierApAgingDto CalculateAgingBuckets(
        decimal currentDebt,
        int paymentTermDays,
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

        var openLiabilities = new List<(DateTime DueDate, decimal Remaining)>();
        var safeTermDays = Math.Max(0, paymentTermDays);

        foreach (var entry in ordered)
        {
            if (entry.Amount <= 0) continue;

            if (entry.Direction == 1)
            {
                DateTime dueDate;
                if (entry.DocType == APDocType.PurchaseInvoice &&
                    grnDueDates.TryGetValue(entry.DocNo, out var grnDue) &&
                    grnDue.HasValue)
                {
                    dueDate = grnDue.Value.Date;
                }
                else
                {
                    dueDate = entry.TransactionDate.Date.AddDays(safeTermDays);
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

            var daysOverdue = (today - dueDate).Days;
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

    public async Task<SupplierDetailDto> LinkCustomerAsync(Guid supplierId, LinkCustomerRequest request, CancellationToken cancellationToken = default)
    {
        SupplierAccess.EnsureStoreOwner(_tenantContext);

        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(supplierId, cancellationToken);
        if (supplier == null)
        {
            throw new NotFoundException("Nhà cung cấp", supplierId);
        }

        supplier.LinkedCustomerId = request.CustomerId.ToString();
        _supplierRepository.Update(supplier);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToDetailDto(supplier);
    }

    private static SupplierDetailDto MapToDetailDto(Supplier s) => new()
    {
        Id = s.Id,
        Code = s.Code,
        Name = s.Name,
        SupplierType = s.SupplierType,
        Phone = s.Phone,
        Email = s.Email,
        Status = s.Status,
        PaymentTermDays = s.PaymentTermDays,
        CreditLimit = s.CreditLimit,
        CurrentDebt = s.CurrentDebt,
        OverdueDebt = s.OverdueDebt,
        LinkedCustomerId = Guid.TryParse(s.LinkedCustomerId, out var cid) ? cid : null,
        CreatedAt = s.CreatedAt,
        TaxCode = s.TaxCode,
        Address = s.Address,
        Ward = s.Ward,
        District = s.District,
        Province = s.Province,
        ContactPerson = s.ContactPerson,
        ContactPhone = s.ContactPhone,
        BankName = s.BankName,
        BankAccountNumber = s.BankAccount ?? s.BankAccountNumber,
        BankAccountHolder = s.AccountHolder ?? s.BankAccountHolder,
        CompanyName = s.CompanyName,
        InvoiceAddress = s.InvoiceAddress,
        Notes = s.Notes
    };

    public async Task<SupplierSearchSuggestionsDto> GetSearchSuggestionsAsync(string query, int limit = 10, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new SupplierSearchSuggestionsDto();
        }

        return await _supplierRepository.GetSearchSuggestionsAsync(query.Trim(), limit, cancellationToken);
    }

    public async Task<PagedResult<SupplierTransactionDto>> GetTransactionsAsync(Guid supplierId, int pageIndex = 1, int pageSize = 20, CancellationToken cancellationToken = default)
    {
        var supplier = await _supplierRepository.GetByIdWithDetailsAsync(supplierId, cancellationToken);
        if (supplier == null || !SupplierAccess.CanViewSupplier(_tenantContext, supplier))
        {
            throw new NotFoundException("Nhà cung cấp", supplierId);
        }

        var effectiveBranchId = BranchScopeGuard.IsBranchScopedEmployee(_tenantContext)
            ? BranchScopeGuard.ResolveRequiredBranchId(_tenantContext, Guid.Empty)
            : (Guid?)null;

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
