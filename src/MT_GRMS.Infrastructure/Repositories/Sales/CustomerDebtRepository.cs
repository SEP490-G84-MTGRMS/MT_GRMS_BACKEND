using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Debt;
using MT_GRMS.Application.Debt.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

/// <summary>
/// Repository thuần truy vấn CSDL cho Khách hàng và Công nợ.
/// Thống nhất 1 nguồn sự thật duy nhất cho đơn phát sinh nợ qua OrderPaymentSplitHelper.GetDebtAmount
/// (cover đủ DEBT, CREDIT, MIXED, trả trước một phần và phiếu đổi hàng DT...).
/// </summary>
public class CustomerDebtRepository : GenericRepository<Customer>, ICustomerDebtRepository
{
    public CustomerDebtRepository(AppDbContext context) : base(context)
    {
    }

    public Task<Customer?> GetByIdReadOnlyAsync(Guid customerId, CancellationToken ct = default)
        => _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId, ct);

    public Task<Customer?> GetByIdForUpdateAsync(string tenantId, Guid customerId, CancellationToken ct = default)
        => _context.Customers.FirstOrDefaultAsync(c => c.Id == customerId && c.TenantId == tenantId, ct);

    public Task<bool> ExistsByPhoneAsync(string tenantId, string phone, CancellationToken ct = default)
        => _context.Customers.AsNoTracking().AnyAsync(c => c.Phone == phone && c.TenantId == tenantId, ct);

    public Task<bool> HasCashbookReferenceAsync(string tenantId, string referenceCode, CancellationToken ct = default)
        => _context.CashbookEntries.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(e => e.TenantId == tenantId && e.ReferenceCode == referenceCode && !e.IsDeleted, ct);

    public async Task<Customer?> GetCustomerWithLockAsync(Guid customerId, CancellationToken ct = default)
    {
        if (_context.Database.IsSqlServer())
        {
            return await _context.Customers
                .FromSqlInterpolated($"SELECT * FROM Customers WITH (UPDLOCK, ROWLOCK) WHERE CustomerID = {customerId}")
                .SingleOrDefaultAsync(ct);
        }

        if (_context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            return await _context.Customers
                .FromSqlInterpolated($"SELECT * FROM \"Customers\" WHERE \"CustomerID\" = {customerId} FOR UPDATE")
                .SingleOrDefaultAsync(ct);
        }

        return await _context.Customers.SingleOrDefaultAsync(p => p.Id == customerId, ct);
    }

    public async Task<Customer?> GetByCodeWithLockAsync(string tenantId, string customerCode, CancellationToken ct = default)
    {
        var normalized = customerCode.Trim().ToUpperInvariant();
        if (_context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            return await _context.Customers
                .FromSqlInterpolated($@"SELECT * FROM ""Customers"" WHERE ""TenantID"" = {tenantId} AND UPPER(""CustomerCode"") = {normalized} AND NOT ""IsDeleted"" FOR UPDATE")
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(ct);
        }

        return await _context.Customers.IgnoreQueryFilters()
            .SingleOrDefaultAsync(c => c.TenantId == tenantId && !c.IsDeleted && c.CustomerCode.ToUpper() == normalized, ct);
    }

    public async Task<List<Customer>> QueryCustomersAsync(
        string tenantId,
        string? keyword,
        string? normalizedTier,
        string? debtStatus,
        bool includeDebtOrderSearch,
        CancellationToken ct = default)
    {
        var query = _context.Customers.AsNoTracking().Where(c => c.TenantId == tenantId);

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim().ToLower();
            var customerIdsFromDebt = includeDebtOrderSearch
                ? await FindCustomerIdsByDebtOrderCodeAsync(tenantId, kw, ct)
                : [];
            query = query.Where(c =>
                c.Name.ToLower().Contains(kw) ||
                c.Phone.Contains(kw) ||
                c.CustomerCode.ToLower().Contains(kw) ||
                customerIdsFromDebt.Contains(c.Id));
        }

        if (!string.IsNullOrWhiteSpace(normalizedTier))
        {
            var tierLower = normalizedTier.ToLower();
            query = query.Where(c => c.MembershipTier.ToLower() == tierLower);
        }

        query = debtStatus switch
        {
            "NO_DEBT" => query.Where(c => c.TotalDebt <= 0m),
            "DEBT" => query.Where(c => c.TotalDebt > 0m),
            _ => query
        };

        return await query.OrderByDescending(c => c.CreatedAt).ToListAsync(ct);
    }

    public async Task<Dictionary<Guid, CustomerDebtOrderStat>> GetDebtOrderStatsAsync(
        string tenantId,
        IReadOnlyCollection<Guid> customerIds,
        CancellationToken ct = default)
    {
        if (customerIds.Count == 0)
            return new Dictionary<Guid, CustomerDebtOrderStat>();

        var rawOrders = await BuildCandidateDebtOrdersQuery(tenantId)
            .Where(o => o.CustomerId.HasValue && customerIds.Contains(o.CustomerId.Value))
            .Select(o => new { CustomerId = o.CustomerId!.Value, o.PaymentMethod, o.PaymentSplitsJson, o.FinalAmount })
            .ToListAsync(ct);

        return rawOrders
            .Select(o => new { o.CustomerId, DebtAmount = OrderPaymentSplitHelper.GetDebtAmount(o.PaymentMethod, o.PaymentSplitsJson, o.FinalAmount) })
            .Where(x => x.DebtAmount > 0m)
            .GroupBy(x => x.CustomerId)
            .ToDictionary(g => g.Key, g => new CustomerDebtOrderStat(g.Count(), g.Sum(x => x.DebtAmount)));
    }

    public async Task<List<CustomerInvoiceSummaryResponse>> GetRecentDebtInvoicesAsync(
        string tenantId,
        Guid customerId,
        int limit = 10,
        CancellationToken ct = default)
    {
        var rawOrders = await BuildCandidateDebtOrdersQuery(tenantId)
            .Where(o => o.CustomerId == customerId)
            .OrderByDescending(o => o.OrderDate)
            .Select(o => new { o.OrderCode, o.OrderDate, o.PaymentMethod, o.PaymentSplitsJson, o.FinalAmount })
            .ToListAsync(ct);

        return rawOrders
            .Select(o => new
            {
                o.OrderCode,
                o.OrderDate,
                DebtAmount = OrderPaymentSplitHelper.GetDebtAmount(o.PaymentMethod, o.PaymentSplitsJson, o.FinalAmount)
            })
            .Where(x => x.DebtAmount > 0m)
            .Take(limit)
            .Select(x => new CustomerInvoiceSummaryResponse(
                x.OrderCode,
                x.OrderDate.ToString("yyyy-MM-dd"),
                x.DebtAmount,
                "Debt"))
            .ToList();
    }

    public async Task<List<CustomerPaymentSummaryResponse>> GetRecentDebtPaymentsAsync(
        string tenantId,
        Guid customerId,
        int limit = 10,
        CancellationToken ct = default)
    {
        var rawReceipts = await _context.CashbookEntries.AsNoTracking()
            .Where(e => e.SourceId == customerId && e.TenantId == tenantId && !e.IsDeleted &&
                (e.SourceType == CashbookSourceTypes.DebtRepayment || e.SourceType == CashbookSourceTypes.Debt) &&
                e.EntryType != CashbookEntryType.Payment)
            .OrderByDescending(e => e.OccurredAtUtc)
            .Select(e => new { e.Id, e.EntryCode, e.ReferenceCode, e.OccurredAtUtc, e.Amount, e.AccountId, e.CreatedBy, e.Description })
            .ToListAsync(ct);

        var reversedIds = await GetReversedReceiptIdsAsync(rawReceipts.Select(r => r.Id).ToList(), ct);
        var activeReceipts = rawReceipts.Where(e => !reversedIds.Contains(e.Id)).Take(limit).ToList();

        var accountIds = activeReceipts.Select(e => e.AccountId).Distinct().ToList();
        var accountTypes = accountIds.Count == 0
            ? new Dictionary<Guid, FinanceAccountType>()
            : await _context.FinanceAccounts.IgnoreQueryFilters().AsNoTracking()
                .Where(a => accountIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => a.AccountType, ct);

        var creatorIds = activeReceipts
            .Where(e => e.CreatedBy.HasValue && e.CreatedBy.Value != Guid.Empty)
            .Select(e => e.CreatedBy!.Value)
            .Distinct()
            .ToHashSet();

        var userNames = new Dictionary<Guid, string>();
        if (creatorIds.Count > 0)
        {
            var idStrings = creatorIds.Select(id => id.ToString()).ToList();
            var users = await _context.Users.AsNoTracking()
                .Where(u => idStrings.Contains(u.Id))
                .Select(u => new { u.Id, u.FullName, u.UserName })
                .ToListAsync(ct);
            foreach (var u in users)
            {
                var guid = MT_GRMS.Application.Common.TenantContext.ResolveDeterministicGuid(u.Id);
                if (guid == Guid.Empty) continue;
                var displayName = !string.IsNullOrWhiteSpace(u.FullName) ? u.FullName.Trim() : u.UserName?.Trim();
                if (!string.IsNullOrEmpty(displayName))
                    userNames[guid] = displayName;
            }
        }

        return activeReceipts.Select(e =>
        {
            string? staffName = e.CreatedBy.HasValue && userNames.TryGetValue(e.CreatedBy.Value, out var name) && !string.IsNullOrWhiteSpace(name)
                ? name.Trim()
                : null;
            var accountType = accountTypes.GetValueOrDefault(e.AccountId, FinanceAccountType.Safe);
            return new CustomerPaymentSummaryResponse(
                string.IsNullOrEmpty(e.ReferenceCode) ? e.EntryCode : e.ReferenceCode,
                e.OccurredAtUtc.ToString("yyyy-MM-dd HH:mm"),
                e.Amount,
                accountType.ToString(),
                staffName,
                e.Description);
        }).ToList();
    }

    public async Task<CustomerKpiSummaryResponse> GetKpiSummaryAsync(string tenantId, CancellationToken ct = default)
    {
        var summary = await _context.Customers.AsNoTracking()
            .Where(c => c.TenantId == tenantId)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                TotalCustomers = g.Count(),
                TotalDebtAR = g.Sum(c => c.TotalDebt),
                DebtorCount = g.Count(c => c.TotalDebt > 0m),
                TotalLoyaltyPoints = g.Sum(c => c.RewardPoints)
            })
            .FirstOrDefaultAsync(ct);

        return summary == null
            ? new CustomerKpiSummaryResponse(0, 0m, 0, 0)
            : new CustomerKpiSummaryResponse(summary.TotalCustomers, summary.TotalDebtAR, summary.DebtorCount, summary.TotalLoyaltyPoints);
    }

    public async Task<List<CustomerDebtLedgerItemResponse>> GetLedgerAsync(Guid customerId, int page, int pageSize, CancellationToken ct = default)
    {
        var candidateOrders = await _context.Orders.AsNoTracking()
            .Where(o => o.CustomerId == customerId &&
                o.Status == "Completed" && !o.IsDeleted &&
                o.FinalAmount > 0m &&
                (o.PaymentMethod == "DEBT" || o.PaymentMethod == "CREDIT" ||
                 (o.PaymentSplitsJson != null && o.PaymentSplitsJson.Contains("CREDIT"))))
            .Select(o => new { o.Id, o.OrderCode, o.FinalAmount, o.OrderDate, o.PaymentMethod, o.PaymentSplitsJson })
            .ToListAsync(ct);

        var debtOrders = candidateOrders
            .Select(o => new
            {
                o.Id,
                o.OrderCode,
                o.OrderDate,
                o.PaymentMethod,
                DebtAmount = OrderPaymentSplitHelper.GetDebtAmount(o.PaymentMethod, o.PaymentSplitsJson, o.FinalAmount)
            })
            .Where(o => o.DebtAmount > 0m)
            .ToList();

        var rawReceipts = await _context.CashbookEntries.AsNoTracking()
            .Where(e => (e.SourceType == CashbookSourceTypes.DebtRepayment || e.SourceType == CashbookSourceTypes.Debt) &&
                e.SourceId == customerId && !e.IsDeleted &&
                e.EntryType != CashbookEntryType.Payment)
            .Select(e => new
            {
                e.Id,
                e.EntryCode,
                e.Amount,
                e.ReferenceCode,
                e.Description,
                e.OccurredAtUtc,
                e.AccountId
            })
            .ToListAsync(ct);

        var receiptAccountIds = rawReceipts.Select(r => r.AccountId).Distinct().ToList();
        var accountTypes = receiptAccountIds.Count == 0
            ? new Dictionary<Guid, FinanceAccountType>()
            : await _context.FinanceAccounts.IgnoreQueryFilters().AsNoTracking()
                .Where(a => receiptAccountIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => a.AccountType, ct);

        var reversedReceiptIds = await GetReversedReceiptIdsAsync(rawReceipts.Select(r => r.Id).ToList(), ct);
        var receipts = rawReceipts
            .Where(r => !reversedReceiptIds.Contains(r.Id))
            .Select(r => new
            {
                r.Id,
                r.EntryCode,
                r.Amount,
                r.ReferenceCode,
                r.Description,
                r.OccurredAtUtc,
                r.AccountId,
                AccountType = accountTypes.GetValueOrDefault(r.AccountId, FinanceAccountType.Safe)
            })
            .ToList();

        var returns = await _context.Orders.AsNoTracking()
            .Where(o => o.CustomerId == customerId && o.DebtOffsetAmount > 0m &&
                o.Status != "Cancelled" && !o.IsDeleted)
            .Select(o => new { o.Id, o.OrderCode, o.DebtOffsetAmount, o.OrderDate })
            .ToListAsync(ct);

        var chronological = debtOrders
            .Select(o => (
                Id: o.Id,
                EntryCode: o.OrderCode,
                EntryType: "DebtIncurred",
                SortPriority: 0,
                Amount: o.DebtAmount,
                Delta: o.DebtAmount,
                ReferenceCode: o.OrderCode,
                Description: string.Equals(o.PaymentMethod, "MIXED", StringComparison.OrdinalIgnoreCase)
                    ? "Bán nợ (thanh toán kết hợp)"
                    : "Bán nợ",
                OccurredAtUtc: o.OrderDate,
                AccountId: (Guid?)null,
                PaymentMethod: (string?)null,
                CashbookEntryId: (Guid?)null
            ))
            .Concat(receipts.Select(e => (
                Id: e.Id,
                EntryCode: e.EntryCode,
                EntryType: "DebtRepayment",
                SortPriority: 1,
                Amount: e.Amount,
                Delta: -e.Amount,
                ReferenceCode: e.ReferenceCode,
                Description: e.Description,
                OccurredAtUtc: e.OccurredAtUtc,
                AccountId: (Guid?)e.AccountId,
                PaymentMethod: (string?)e.AccountType.ToString(),
                CashbookEntryId: (Guid?)e.Id
            )))
            .Concat(returns.Select(o => (
                Id: o.Id,
                EntryCode: $"{o.OrderCode}-RET",
                EntryType: "GoodsReturnOffset",
                SortPriority: 1,
                Amount: o.DebtOffsetAmount,
                Delta: -o.DebtOffsetAmount,
                ReferenceCode: o.OrderCode,
                Description: "Trả hàng trừ công nợ",
                OccurredAtUtc: o.OrderDate,
                AccountId: (Guid?)null,
                PaymentMethod: (string?)null,
                CashbookEntryId: (Guid?)null
            )))
            .OrderBy(e => e.OccurredAtUtc)
            .ThenBy(e => e.SortPriority)
            .ThenBy(e => e.EntryCode, StringComparer.Ordinal)
            .ToList();

        var totalIncreased = chronological.Where(x => x.Delta > 0m).Sum(x => x.Amount);
        var totalDecreased = chronological.Where(x => x.Delta < 0m).Sum(x => x.Amount);
        var currentBalance = totalIncreased - totalDecreased;
        var totalCount = chronological.Count;

        decimal running = 0m;
        var withBalances = new List<CustomerDebtLedgerItemResponse>(chronological.Count);
        foreach (var item in chronological)
        {
            var before = running;
            running += item.Delta;
            withBalances.Add(new CustomerDebtLedgerItemResponse(
                item.Id, item.EntryCode, customerId, item.EntryType, item.Amount,
                before, running, item.ReferenceCode, item.Description, item.OccurredAtUtc,
                item.AccountId, item.PaymentMethod, item.CashbookEntryId,
                TotalIncreased: totalIncreased,
                TotalDecreased: totalDecreased,
                CurrentBalance: currentBalance,
                TotalCount: totalCount));
        }

        withBalances.Reverse();
        var clampedSize = Math.Clamp(pageSize, 1, 200);
        return withBalances
            .Skip((Math.Max(page, 1) - 1) * clampedSize)
            .Take(clampedSize)
            .ToList();
    }

    private IQueryable<Order> BuildCandidateDebtOrdersQuery(string tenantId)
        => _context.Orders.AsNoTracking()
            .Where(o => o.TenantId == tenantId &&
                o.Status == "Completed" && !o.IsDeleted &&
                o.FinalAmount > 0m &&
                (o.PaymentMethod == "DEBT" || o.PaymentMethod == "CREDIT" ||
                 (o.PaymentSplitsJson != null && o.PaymentSplitsJson.Contains("CREDIT"))));

    private async Task<List<Guid>> FindCustomerIdsByDebtOrderCodeAsync(string tenantId, string keywordLower, CancellationToken ct)
    {
        var candidates = await _context.Orders.AsNoTracking()
            .Where(o => o.TenantId == tenantId && o.CustomerId.HasValue && !o.IsDeleted &&
                o.OrderCode.ToLower().Contains(keywordLower) &&
                (o.PaymentMethod == "DEBT" || o.PaymentMethod == "CREDIT" ||
                 (o.PaymentSplitsJson != null && o.PaymentSplitsJson.Contains("CREDIT"))))
            .Select(o => new { CustomerId = o.CustomerId!.Value, o.PaymentMethod, o.PaymentSplitsJson, o.FinalAmount })
            .ToListAsync(ct);

        return candidates
            .Where(o => OrderPaymentSplitHelper.GetDebtAmount(o.PaymentMethod, o.PaymentSplitsJson, o.FinalAmount) > 0m)
            .Select(o => o.CustomerId)
            .Distinct()
            .ToList();
    }

    private async Task<HashSet<Guid>> GetReversedReceiptIdsAsync(List<Guid> receiptIds, CancellationToken ct)
    {
        if (receiptIds.Count == 0)
            return new HashSet<Guid>();

        var reversals = await _context.CashbookEntries.AsNoTracking()
            .Where(r => !r.IsDeleted &&
                (r.SourceType == CashbookSourceTypes.Compensating || r.SourceType == CashbookSourceTypes.Reversal) &&
                ((r.SourceId.HasValue && receiptIds.Contains(r.SourceId.Value)) ||
                 (r.ReversedEntryId.HasValue && receiptIds.Contains(r.ReversedEntryId.Value))))
            .Select(r => new { r.SourceId, r.ReversedEntryId })
            .ToListAsync(ct);

        return reversals
            .SelectMany(r => new[] { r.SourceId, r.ReversedEntryId })
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .ToHashSet();
    }
}
