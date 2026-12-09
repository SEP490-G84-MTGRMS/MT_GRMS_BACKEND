using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Finance.Payments.Dtos;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.Finance.Payments;

/// <summary>
/// Cài đặt nghiệp vụ lấy cấu hình VietQR công khai và kiểm tra trạng thái thanh toán cho màn Bán hàng POS.
/// </summary>
public class PosPaymentService : IPosPaymentService
{
    private readonly IPosPaymentRepository _repository;
    private readonly ITenantContext _tenantContext;

    public PosPaymentService(
        IPosPaymentRepository repository,
        ITenantContext tenantContext)
    {
        _repository = repository;
        _tenantContext = tenantContext;
    }

    /// <summary>Lấy cấu hình VietQR công khai của chi nhánh/đơn hàng (không fallback sai chi nhánh).</summary>
    public async Task<PublicQrConfigResponse> GetPublicQrConfigAsync(
        PublicQrConfigQuery query,
        string? headerTenantId,
        CancellationToken cancellationToken = default)
    {
        var resolvedTenantId = ResolveTenantId(query.TenantId, headerTenantId);
        if (string.IsNullOrWhiteSpace(resolvedTenantId))
        {
            throw new BusinessException("TENANT_REQUIRED", "Không xác định được cửa hàng để lấy cấu hình VietQR.");
        }

        var tenant = await _repository.GetTenantByIdAsync(resolvedTenantId, cancellationToken);

        Branch? branch = null;
        if (query.BranchId.HasValue && query.BranchId.Value != Guid.Empty)
        {
            branch = await _repository.GetBranchByIdAsync(resolvedTenantId, query.BranchId.Value, cancellationToken);
        }

        Order? order = null;
        if (!string.IsNullOrWhiteSpace(query.OrderCode))
        {
            if (branch != null)
            {
                order = await _repository.GetOrderByCodeInBranchAsync(
                    resolvedTenantId,
                    branch.Id,
                    query.OrderCode.Trim(),
                    cancellationToken);
            }

            if (order == null)
            {
                throw new NotFoundException("Không tìm thấy đơn hàng để phát mã VietQR.");
            }

            if (!order.FinanceAccountId.HasValue)
            {
                throw new BusinessException("CONFLICT", "Đơn hàng chưa chốt tài khoản ngân hàng; không thể phát mã VietQR.");
            }
        }

        Guid? selectedBankId = null;
        if (order != null)
        {
            selectedBankId = order.FinanceAccountId;
        }
        else if (query.FinanceAccountId.HasValue && query.FinanceAccountId.Value != Guid.Empty)
        {
            selectedBankId = query.FinanceAccountId.Value;
        }
        else if (branch != null)
        {
            selectedBankId = branch.CurrentBankFinanceAccountId;
        }

        FinanceAccount? bank = null;
        if (branch != null)
        {
            var requireActive = order == null;
            if (selectedBankId.HasValue)
            {
                bank = await _repository.GetBranchBankAccountAsync(
                    resolvedTenantId,
                    branch.Id,
                    selectedBankId.Value,
                    requireActive,
                    cancellationToken);
            }

            // Chỉ fallback sang TK hoạt động khác của chi nhánh / toàn cửa hàng khi không chỉ định đích danh đơn hàng hay TK cụ thể
            if (bank == null && order == null && !query.FinanceAccountId.HasValue)
            {
                bank = await _repository.GetFallbackBankAccountAsync(resolvedTenantId, branch.Id, cancellationToken);
            }
        }

        if (bank == null)
        {
            if (query.BranchId.HasValue && query.BranchId.Value != Guid.Empty)
            {
                throw new NotFoundException("Chi nhánh chưa được cấu hình tài khoản nhận chuyển khoản.");
            }
            throw new NotFoundException("Cửa hàng chưa cấu hình tài khoản ngân hàng nhận VietQR.");
        }

        return new PublicQrConfigResponse(
            TenantId: resolvedTenantId,
            TenantPrefix: GetTenantPrefix(resolvedTenantId),
            BranchId: query.BranchId,
            PaymentAccountId: bank.Id,
            FinanceAccountId: bank.Id,
            BankCode: bank.BankCode ?? string.Empty,
            BankName: bank.BankName ?? string.Empty,
            BankAccountNumber: bank.AccountNumber ?? string.Empty,
            BankAccountName: bank.AccountHolderName ?? string.Empty,
            IsActive: true,
            VerificationMode: "MANUAL"
        );
    }

    /// <summary>Kiểm tra trạng thái thanh toán của đơn hàng theo OrderCode (có bảo vệ phạm vi chi nhánh).</summary>
    public async Task<OrderPaymentStatusResponse> CheckOrderPaymentStatusAsync(
        string orderCode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(orderCode))
        {
            throw new BusinessException("VALIDATION_ERROR", "Mã đơn hàng không được để trống.");
        }

        var normalized = orderCode.Trim().ToUpperInvariant();
        var order = await _repository.FindOrderByCodeAsync(normalized, cancellationToken);
        if (order == null)
        {
            throw new NotFoundException("Không tìm thấy đơn hàng.");
        }

        BranchScopeGuard.EnsureCanAccessBranch(_tenantContext, order.BranchId);

        var isPaid = false;
        if (string.Equals(order.PaymentStatus, "PAID", StringComparison.OrdinalIgnoreCase))
        {
            isPaid = true;
        }
        else if (string.Equals(order.Status, "Completed", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(order.PaymentStatus, "UNPAID", StringComparison.OrdinalIgnoreCase))
        {
            isPaid = true;
        }

        var expectedBankAmount = OrderPaymentSplitHelper.GetBankAmount(order);
        if (expectedBankAmount <= 0m)
        {
            expectedBankAmount = order.FinalAmount;
        }

        var depositAmount = order.DepositAmount;
        var remainingAmount = isPaid ? 0m : Math.Max(0m, expectedBankAmount - depositAmount);

        return new OrderPaymentStatusResponse(
            OrderCode: order.OrderCode,
            Status: order.Status,
            IsPaid: isPaid,
            PaymentStatus: order.PaymentStatus,
            FinalAmount: order.FinalAmount,
            DepositAmount: depositAmount,
            RemainingAmount: remainingAmount,
            UpdatedAt: order.UpdatedAt,
            ExpectedBankAmount: expectedBankAmount,
            OverpaidAmount: order.OverpaidAmount,
            OverpaidRefunded: order.OverpaidRefunded
        );
    }

    /// <summary>Xác định TenantId theo thứ tự ưu tiên: query -> header X-Tenant-Id -> phiên đăng nhập.</summary>
    private string ResolveTenantId(string? queryTenantId, string? headerTenantId)
    {
        if (!string.IsNullOrWhiteSpace(queryTenantId))
        {
            return queryTenantId.Trim();
        }

        if (!string.IsNullOrWhiteSpace(headerTenantId))
        {
            return headerTenantId.Trim();
        }

        if (!string.IsNullOrWhiteSpace(_tenantContext.CurrentTenantId))
        {
            return _tenantContext.CurrentTenantId.Trim();
        }

        return string.Empty;
    }

    /// <summary>Sinh tiền tố 4 ký tự đại diện gian hàng gắn vào nội dung chuyển khoản VietQR động.</summary>
    public static string GetTenantPrefix(string tenantId)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return "MT01";
        }
        if (tenantId.Contains("an_nhien_02", StringComparison.OrdinalIgnoreCase))
        {
            return "AN02";
        }
        if (tenantId.Contains("an_nhien_01", StringComparison.OrdinalIgnoreCase))
        {
            return "AN01";
        }
        if (tenantId.Contains("cau_giay", StringComparison.OrdinalIgnoreCase))
        {
            return "CG01";
        }

        var clean = new string(tenantId.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (clean.Length >= 4)
        {
            return clean[^4..];
        }
        return "MT01";
    }
}
