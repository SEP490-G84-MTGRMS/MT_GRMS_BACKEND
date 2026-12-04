using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.BusinessDays;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class BusinessDayClosingRepository : IBusinessDayClosingRepository
{
    private readonly AppDbContext _context;
    public BusinessDayClosingRepository(AppDbContext context) => _context = context;

    public Task<bool> IsBranchAccessibleAsync(string tenantId, Guid branchId, CancellationToken cancellationToken = default) =>
        _context.Branches.AnyAsync(b => b.TenantId == tenantId && b.Id == branchId, cancellationToken);

    public async Task<TimeSpan> GetBusinessDayStartTimeAsync(string tenantId, Guid branchId, CancellationToken cancellationToken = default) =>
        await _context.Branches.Where(b => b.TenantId == tenantId && b.Id == branchId).Select(b => b.BusinessDayStartTime).FirstOrDefaultAsync(cancellationToken) is var value && value != default ? value : new TimeSpan(6, 0, 0);

    public Task<BusinessDayClosing?> GetAsync(string tenantId, Guid branchId, DateOnly businessDate, CancellationToken cancellationToken = default) =>
        _context.BusinessDayClosings.FirstOrDefaultAsync(x => x.TenantId == tenantId && x.BranchId == branchId && x.BusinessDate == businessDate && x.IsActive, cancellationToken);

    public Task<BusinessDayClosing?> GetLatestAsync(string tenantId, Guid branchId, DateOnly businessDate, CancellationToken cancellationToken = default) =>
        _context.BusinessDayClosings.Where(x => x.TenantId == tenantId && x.BranchId == branchId && x.BusinessDate == businessDate)
            .OrderByDescending(x => x.Version).FirstOrDefaultAsync(cancellationToken);

    public Task<BusinessDayClosing?> GetByIdAsync(string tenantId, Guid id, CancellationToken cancellationToken = default) =>
        _context.BusinessDayClosings.FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == id, cancellationToken);

    public async Task<IReadOnlyList<BusinessDayClosing>> GetHistoryAsync(string tenantId, Guid branchId, DateOnly businessDate, CancellationToken cancellationToken = default) =>
        await _context.BusinessDayClosings.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.BranchId == branchId && x.BusinessDate == businessDate)
            .OrderByDescending(x => x.Version).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ShiftZReport>> GetShiftsAsync(string tenantId, Guid branchId, DateOnly businessDate, CancellationToken cancellationToken = default) =>
        await _context.ShiftZReports.Include(x => x.CashMovements)
            .Where(x => x.TenantId == tenantId && x.BranchId == branchId && x.BusinessDate == businessDate)
            .OrderBy(x => x.OpenedAtUtc).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Order>> GetShiftlessOrdersAsync(string tenantId, Guid branchId, DateOnly businessDate, CancellationToken cancellationToken = default) =>
        await _context.Orders.Where(x => x.TenantId == tenantId && x.BranchId == branchId && x.ShiftId == null && x.BusinessDate == businessDate)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> GetPostedPosSaleOrderIdsAsync(string tenantId, Guid branchId, Guid[] orderIds, CancellationToken cancellationToken = default) =>
        await _context.CashbookEntries.AsNoTracking()
            .Where(entry => entry.TenantId == tenantId && entry.BranchId == branchId && !entry.IsDeleted &&
                entry.Account != null && entry.Account.AccountType == FinanceAccountType.Safe &&
                entry.EntryType == CashbookEntryType.Receipt &&
                (entry.SourceType == "POS_SALE" || entry.SourceType == "PREORDER_DEPOSIT" || entry.SourceType == "PREORDER_PICKUP") &&
                entry.Amount > 0 &&
                entry.SourceId.HasValue && orderIds.Contains(entry.SourceId.Value))
            .Select(entry => entry.SourceId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken);

    public Task<bool> HasPendingPaymentOrdersAsync(string tenantId, Guid branchId, DateOnly businessDate, CancellationToken cancellationToken = default) =>
        _context.Orders.AnyAsync(x => x.TenantId == tenantId && x.BranchId == branchId && x.BusinessDate == businessDate &&
            x.Status == "PendingPayment" && (x.PaymentStatus == "PENDING_PAYMENT" || x.PaymentStatus == "PARTIALLY_PAID"), cancellationToken);

    public async Task<IReadOnlyList<FinanceAccount>> GetFundsAsync(string tenantId, Guid branchId, CancellationToken cancellationToken = default) =>
        await _context.FinanceAccounts
            .Where(x => x.TenantId == tenantId && x.BranchId == branchId && x.IsActive)
            .OrderBy(x => x.AccountType).ThenBy(x => x.AccountName)
            .ToListAsync(cancellationToken);

    public Task<decimal> GetSafeRefundsAsync(string tenantId, Guid branchId, DateTime periodStartUtc, DateTime periodEndUtc, CancellationToken cancellationToken = default) =>
        _context.CashbookEntries.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.BranchId == branchId && !x.IsDeleted &&
                x.Account != null && x.Account.AccountType == MT_GRMS.Domain.Enums.FinanceAccountType.Safe &&
                x.EntryType == MT_GRMS.Domain.Enums.CashbookEntryType.Payment &&
                x.SourceType == "RETURN_REFUND" && x.OccurredAtUtc >= periodStartUtc && x.OccurredAtUtc < periodEndUtc)
            .SumAsync(x => x.Amount, cancellationToken);

    public Task AddAsync(BusinessDayClosing closing, CancellationToken cancellationToken = default) =>
        _context.BusinessDayClosings.AddAsync(closing, cancellationToken).AsTask();
}
