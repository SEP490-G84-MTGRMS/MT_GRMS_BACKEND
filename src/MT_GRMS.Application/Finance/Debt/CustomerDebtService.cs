using FluentValidation;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Debt.Dtos;
using MT_GRMS.Application.Notifications;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Debt;

/// <summary>
/// Dịch vụ Khách hàng &amp; Công nợ (tách 2 file partial rõ vai trò):
/// 1. CustomerDebtService.cs           : Thu nợ khách hàng (Luật 2 két Safe/Bank, chặn Till, khóa FOR UPDATE).
/// 2. CustomerDebtService.Customers.cs : Danh sách, chi tiết (kèm hóa đơn ghi nợ &amp; lịch sử thu nợ), thêm và sửa hồ sơ.
/// </summary>
public partial class CustomerDebtService : ICustomerDebtService
{
    private readonly ICustomerDebtRepository _debtRepo;
    private readonly ICashbookService _cashbookService;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;
    private readonly NotificationOutbox? _notificationOutbox;
    private readonly IValidator<RepayDebtRequest> _repayValidator;
    private readonly IValidator<CreateCustomerRequest> _createValidator;
    private readonly IValidator<UpdateCustomerRequest> _updateValidator;

    public CustomerDebtService(
        ICustomerDebtRepository debtRepo,
        ICashbookService cashbookService,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork,
        NotificationOutbox? notificationOutbox = null,
        IValidator<RepayDebtRequest>? repayValidator = null,
        IValidator<CreateCustomerRequest>? createValidator = null,
        IValidator<UpdateCustomerRequest>? updateValidator = null)
    {
        _debtRepo = debtRepo;
        _cashbookService = cashbookService;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
        _notificationOutbox = notificationOutbox;
        _repayValidator = repayValidator ?? new RepayDebtRequestValidator();
        _createValidator = createValidator ?? new CreateCustomerRequestValidator();
        _updateValidator = updateValidator ?? new UpdateCustomerRequestValidator();
    }

    public async Task<RepaymentResultResponse> RepayDebtAsync(RepayDebtRequest request, CancellationToken ct = default)
    {
        TenantRoleGuard.RequireStoreOwner(_tenantContext, "thu nợ khách hàng");
        await _repayValidator.ValidateAndThrowAsync(request, ct);

        return await _unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var customer = await _debtRepo.GetCustomerWithLockAsync(request.CustomerId, token)
                ?? throw new NotFoundException("Không tìm thấy khách hàng.");

            if (request.Amount > customer.TotalDebt)
                throw new BusinessException("REPAYMENT_EXCEEDS_DEBT", "Số tiền thu không được vượt quá tổng dư nợ hiện tại.");

            var balanceBefore = customer.TotalDebt;
            customer.TotalDebt -= request.Amount;
            customer.LastRepaymentAtUtc = DateTime.UtcNow;
            customer.UpdatedAt = DateTime.UtcNow;

            var referenceCode = string.IsNullOrWhiteSpace(request.ReferenceCode)
                ? $"PAY-{Guid.NewGuid():N}"
                : request.ReferenceCode.Trim();
            var description = string.IsNullOrWhiteSpace(request.Notes)
                ? $"Thu nợ khách hàng {customer.Name}"
                : request.Notes.Trim();

            var cashbookEntry = await _cashbookService.ReceiveCashAsync(new SystemCashReceiptRequest(
                AccountId: request.PaymentSourceAccountId,
                Amount: request.Amount,
                SourceType: CashbookSourceTypes.DebtRepayment,
                SourceId: customer.Id,
                ReferenceCode: referenceCode,
                Description: description,
                CounterpartyType: CounterpartyType.CUSTOMER,
                CounterpartyName: customer.Name,
                DisallowTill: true), token);

            if (customer.TotalDebt == 0m && _notificationOutbox != null)
            {
                await _notificationOutbox.EnqueueAsync(_tenantContext.CurrentTenantId, cashbookEntry.Id, new BusinessNotification(
                    BusinessNotificationTypes.CustomerDebtSettled,
                    "Khách hàng đã thanh toán hết nợ",
                    $"Khách hàng {customer.Name} ({customer.CustomerCode}) đã hết dư nợ.",
                    $"/store-owner/customers?search={Uri.EscapeDataString(customer.CustomerCode)}"), token);
            }

            await _unitOfWork.SaveChangesAsync(token);
            return new RepaymentResultResponse(
                cashbookEntry.Id,
                cashbookEntry.EntryCode,
                request.Amount,
                balanceBefore,
                customer.TotalDebt);
        }, ct);
    }
}
