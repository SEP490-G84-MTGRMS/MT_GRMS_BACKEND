using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Finance.Payments;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Cài đặt truy vấn EF Core cho thanh toán VietQR trên màn Bán hàng POS.
/// </summary>
public class PosPaymentRepository : IPosPaymentRepository
{
    private readonly AppDbContext _context;

    public PosPaymentRepository(AppDbContext context)
    {
        _context = context;
    }

    /// <summary>Lấy thông tin gian hàng theo TenantId (không tracking).</summary>
    public async Task<Tenant?> GetTenantByIdAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        return await _context.Tenants
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == tenantId && !t.IsDeleted, cancellationToken);
    }

    /// <summary>Lấy thông tin chi nhánh thuộc gian hàng (không tracking).</summary>
    public async Task<Branch?> GetBranchByIdAsync(string tenantId, Guid branchId, CancellationToken cancellationToken = default)
    {
        return await _context.Branches
            .AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == branchId && b.TenantId == tenantId && !b.IsDeleted, cancellationToken);
    }

    /// <summary>Tìm đơn hàng theo mã đơn trong phạm vi một chi nhánh.</summary>
    public async Task<Order?> GetOrderByCodeInBranchAsync(
        string tenantId,
        Guid branchId,
        string orderCode,
        CancellationToken cancellationToken = default)
    {
        return await _context.Orders
            .AsNoTracking()
            .FirstOrDefaultAsync(
                o => o.TenantId == tenantId && o.BranchId == branchId && o.OrderCode == orderCode && !o.IsDeleted,
                cancellationToken);
    }

    /// <summary>Lấy tài khoản ngân hàng (AccountType = Bank) thuộc chi nhánh hiện tại hoặc dùng chung toàn cửa hàng.</summary>
    public async Task<FinanceAccount?> GetBranchBankAccountAsync(
        string tenantId,
        Guid branchId,
        Guid financeAccountId,
        bool requireActive,
        CancellationToken cancellationToken = default)
    {
        var query = _context.FinanceAccounts
            .AsNoTracking()
            .Where(a =>
                a.Id == financeAccountId
                && a.TenantId == tenantId
                && (a.BranchId == branchId || a.BranchId == null)
                && a.AccountType == FinanceAccountType.Bank
                && !a.IsDeleted);

        if (requireActive)
        {
            query = query.Where(a => a.IsActive);
        }

        return await query.FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Lấy tài khoản ngân hàng đang hoạt động dự phòng cho chi nhánh (ưu tiên chi nhánh hiện tại → dùng chung toàn cửa hàng).</summary>
    public async Task<FinanceAccount?> GetFallbackBankAccountAsync(
        string tenantId,
        Guid branchId,
        CancellationToken cancellationToken = default)
    {
        return await _context.FinanceAccounts
            .AsNoTracking()
            .Where(a =>
                a.TenantId == tenantId
                && (a.BranchId == branchId || a.BranchId == null)
                && a.AccountType == FinanceAccountType.Bank
                && a.IsActive
                && !a.IsDeleted
                && !string.IsNullOrWhiteSpace(a.BankCode)
                && !string.IsNullOrWhiteSpace(a.AccountNumber))
            .OrderByDescending(a => a.BranchId == branchId)
            .ThenByDescending(a => a.IsDefaultForVietQr)
            .ThenBy(a => a.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Tìm đơn hàng theo mã đơn chuẩn hóa (hỗ trợ cả dạng có và không có tiền tố HD).</summary>
    public async Task<Order?> FindOrderByCodeAsync(string normalizedOrderCode, CancellationToken cancellationToken = default)
    {
        var withPrefix = $"HD{normalizedOrderCode}";
        var withoutPrefix = normalizedOrderCode.Replace("HD", string.Empty);

        return await _context.Orders
            .AsNoTracking()
            .FirstOrDefaultAsync(
                o => !o.IsDeleted && (
                    o.OrderCode == normalizedOrderCode
                    || o.OrderCode == withPrefix
                    || o.OrderCode == withoutPrefix),
                cancellationToken);
    }
}
