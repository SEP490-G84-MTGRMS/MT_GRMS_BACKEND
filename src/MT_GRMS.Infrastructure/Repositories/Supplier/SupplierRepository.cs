using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Suppliers;
using MT_GRMS.Application.Suppliers.Dtos;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Repositories;

public class SupplierRepository : GenericRepository<Supplier>, ISupplierRepository
{
    private readonly ITenantContext _tenantContext;

    public SupplierRepository(AppDbContext context, ITenantContext tenantContext) : base(context)
    {
        _tenantContext = tenantContext;
    }

    public async Task<Supplier?> GetByIdWithDetailsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Suppliers
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
    }

    public async Task<bool> ExistsByCodeAsync(string code, CancellationToken cancellationToken = default)
    {
        return await _context.Suppliers.AnyAsync(s => s.Code == code, cancellationToken);
    }

    public async Task<bool> ExistsByTaxCodeAsync(string taxCode, Guid? excludeSupplierId = null, CancellationToken cancellationToken = default)
    {
        var normalized = taxCode.Trim().ToLower();
        return await _context.Suppliers.AnyAsync(
            s => s.TaxCode != null
                 && s.TaxCode.Trim().ToLower() == normalized
                 && (!excludeSupplierId.HasValue || s.Id != excludeSupplierId.Value),
            cancellationToken);
    }

    public async Task<int> CountTodayAsync(CancellationToken cancellationToken = default)
    {
        var today = DateTime.UtcNow.Date;
        return await _context.Suppliers
            .IgnoreQueryFilters()
            .CountAsync(s => s.TenantId == _tenantContext.CurrentTenantId && s.CreatedAt.Date == today, cancellationToken);
    }

    public async Task<(IReadOnlyList<Supplier> Items, int TotalCount)> GetPagedListAsync(
        string? searchTerm,
        SupplierType? supplierType,
        SupplierStatus? status,
        Guid? categoryId,
        int pageIndex,
        int pageSize,
        string? code = null,
        string? name = null,
        string? contactPerson = null,
        string? phone = null,
        List<Guid>? supplierIds = null,
        List<Guid>? productIds = null,
        List<string>? contactPersons = null,
        List<string>? phones = null,
        List<string>? codes = null,
        List<string>? names = null,
        string? category = null,
        CancellationToken cancellationToken = default)
    {
        _ = categoryId;
        _ = category;
        _ = productIds;

        var query = _context.Suppliers.AsNoTracking();

        if (supplierIds != null && supplierIds.Any())
        {
            query = query.Where(s => supplierIds.Contains(s.Id));
        }

        if (codes != null && codes.Any())
        {
            var codeTerms = codes.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim().ToLower()).ToList();
            if (codeTerms.Any())
            {
                query = WhereAnyContains(query, s => s.Code, codeTerms, ignoreCase: true);
            }
        }

        if (names != null && names.Any())
        {
            var nameTerms = names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim().ToLower()).ToList();
            if (nameTerms.Any())
            {
                query = WhereAnyContains(query, s => s.Name, nameTerms, ignoreCase: true);
            }
        }

        if (contactPersons != null && contactPersons.Any())
        {
            var cleanContacts = contactPersons
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim().ToLower())
                .ToList();
            if (cleanContacts.Any())
            {
                query = WhereAnyContains(query, s => s.ContactPerson, cleanContacts, ignoreCase: true);
            }
        }

        if (phones != null && phones.Any())
        {
            var cleanPhones = phones
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .ToList();
            if (cleanPhones.Any())
            {
                query = WhereAnyContains(query, s => s.Phone, cleanPhones, ignoreCase: false);
            }
        }

        if (!string.IsNullOrWhiteSpace(code))
        {
            var codeTerm = code.Trim().ToLower();
            query = query.Where(s => s.Code.ToLower().Contains(codeTerm));
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            var nameTerm = name.Trim().ToLower();
            query = query.Where(s => s.Name.ToLower().Contains(nameTerm));
        }

        if (!string.IsNullOrWhiteSpace(contactPerson))
        {
            var contactTerm = contactPerson.Trim().ToLower();
            query = query.Where(s => s.ContactPerson.ToLower().Contains(contactTerm));
        }

        if (!string.IsNullOrWhiteSpace(phone))
        {
            var phoneTerm = phone.Trim();
            query = query.Where(s => s.Phone.Contains(phoneTerm));
        }

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim().ToLower();
            query = query.Where(s =>
                s.Name.ToLower().Contains(term) ||
                s.Code.ToLower().Contains(term) ||
                s.Phone.Contains(term) ||
                (s.TaxCode != null && s.TaxCode.ToLower().Contains(term)) ||
                s.ContactPerson.ToLower().Contains(term));
        }

        if (supplierType.HasValue)
        {
            query = query.Where(s => s.SupplierType == supplierType.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(s => s.Status == status.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderByDescending(s => s.CreatedAt)
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    public async Task<SupplierSearchSuggestionsDto> GetSearchSuggestionsAsync(
        string query,
        int limit = 10,
        CancellationToken cancellationToken = default)
    {
        var result = new SupplierSearchSuggestionsDto();
        if (string.IsNullOrWhiteSpace(query)) return result;

        var term = query.Trim().ToLower();
        var supplierQuery = _context.Suppliers.AsNoTracking();

        result.Suppliers = await supplierQuery
            .Where(s => s.Name.ToLower().Contains(term) || s.Code.ToLower().Contains(term) || (s.TaxCode != null && s.TaxCode.ToLower().Contains(term)))
            .OrderBy(s => s.Name)
            .Take(limit)
            .Select(s => new SupplierSuggestionItemDto
            {
                Id = s.Id,
                Code = s.Code,
                Name = s.Name
            })
            .ToListAsync(cancellationToken);

        result.ContactPersons = await supplierQuery
            .Where(s => !string.IsNullOrEmpty(s.ContactPerson) && s.ContactPerson.ToLower().Contains(term))
            .OrderBy(s => s.ContactPerson)
            .Take(limit)
            .Select(s => new ContactPersonSuggestionItemDto
            {
                Name = s.ContactPerson,
                SupplierId = s.Id,
                SupplierName = s.Name
            })
            .ToListAsync(cancellationToken);

        result.Phones = await supplierQuery
            .Where(s => !string.IsNullOrEmpty(s.Phone) && s.Phone.Contains(term))
            .OrderBy(s => s.Phone)
            .Take(limit)
            .Select(s => new PhoneSuggestionItemDto
            {
                Phone = s.Phone,
                SupplierId = s.Id,
                SupplierName = s.Name
            })
            .ToListAsync(cancellationToken);

        return result;
    }

    public async Task<bool> HasLedgerTransactionsAsync(Guid supplierId, APDocType docType, CancellationToken cancellationToken = default)
    {
        return await _context.SupplierDebtHistories
            .AnyAsync(l => l.SupplierId == supplierId && l.DocType == docType, cancellationToken);
    }

    public async Task<SupplierDebtHistory?> GetLedgerByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
    {
        return await _context.SupplierDebtHistories
            .FirstOrDefaultAsync(l => l.IdempotencyKey == idempotencyKey, cancellationToken);
    }

    public async Task AddLedgerAsync(SupplierDebtHistory ledger, CancellationToken cancellationToken = default)
    {
        await _context.SupplierDebtHistories.AddAsync(ledger, cancellationToken);
    }

    public async Task<(IReadOnlyList<SupplierDebtHistory> Items, int TotalCount)> GetPagedLedgerAsync(
        Guid supplierId,
        DateTime? fromDate,
        DateTime? toDate,
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default,
        APDocType? docType = null)
    {
        var query = _context.SupplierDebtHistories
            .Where(l => l.SupplierId == supplierId)
            .AsNoTracking();

        if (fromDate.HasValue)
        {
            query = query.Where(l => l.TransactionDate >= fromDate.Value);
        }

        if (toDate.HasValue)
        {
            var effectiveTo = toDate.Value.TimeOfDay == TimeSpan.Zero
                ? toDate.Value.Date.AddDays(1).AddTicks(-1)
                : toDate.Value;
            query = query.Where(l => l.TransactionDate <= effectiveTo);
        }

        if (docType.HasValue)
        {
            query = query.Where(l => l.DocType == docType.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderByDescending(l => l.TransactionDate)
            .ThenByDescending(l => l.CreatedAt)
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    public async Task<int> CountLedgersByDocNoPrefixAsync(string docNoPrefix, CancellationToken cancellationToken = default)
    {
        return await _context.SupplierDebtHistories
            .AsNoTracking()
            .CountAsync(l => l.DocNo.StartsWith(docNoPrefix), cancellationToken);
    }

    public async Task<IReadOnlyList<SupplierDebtHistory>> GetAllLedgersForSupplierAsync(
        Guid supplierId,
        CancellationToken cancellationToken = default)
    {
        return await _context.SupplierDebtHistories
            .Where(l => l.SupplierId == supplierId)
            .AsNoTracking()
            .OrderBy(l => l.TransactionDate)
            .ThenBy(l => l.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, DateTime?>> GetConfirmedGrnDueDatesByCodesAsync(
        Guid supplierId,
        IEnumerable<string> grnCodes,
        CancellationToken cancellationToken = default)
    {
        var codeList = grnCodes
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (codeList.Count == 0)
        {
            return new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
        }

        var rows = await _context.GoodsReceipts
            .AsNoTracking()
            .Where(g => g.SupplierId == supplierId && g.Status == "COMPLETED" && codeList.Contains(g.Code))
            .Select(g => new { g.Code, g.PaymentDueDate })
            .ToListAsync(cancellationToken);

        var result = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (!result.ContainsKey(row.Code))
            {
                result[row.Code] = row.PaymentDueDate;
            }
        }

        return result;
    }

    public async Task<(IReadOnlyList<SupplierTransactionDto> Items, int TotalCount)> GetPagedTransactionsAsync(
        Guid supplierId,
        Guid? branchId,
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = _context.GoodsReceipts
            .AsNoTracking()
            .Include(gr => gr.Branch)
            .Where(gr => !gr.IsDeleted && gr.SupplierId == supplierId && gr.Status != "DRAFT");

        if (branchId.HasValue && branchId.Value != Guid.Empty)
        {
            query = query.Where(gr => gr.BranchId == branchId.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var safePage = Math.Max(1, pageIndex);
        var safeSize = Math.Clamp(pageSize, 1, 100);

        var items = await query
            .OrderByDescending(gr => gr.ReceivedAtUtc)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .Select(gr => new SupplierTransactionDto
            {
                Id = gr.Id,
                TransactionCode = gr.Code,
                TransactionType = "GRN",
                TransactionDate = gr.ReceivedAtUtc,
                DeliveryDate = gr.ConfirmedAtUtc ?? gr.ReceivedAtUtc,
                Amount = gr.GrandTotal,
                Status = gr.Status,
                BranchId = gr.BranchId,
                BranchName = gr.Branch != null ? gr.Branch.Name : string.Empty
            })
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    private static IQueryable<T> WhereAnyContains<T>(
        IQueryable<T> query,
        Expression<Func<T, string>> selector,
        IReadOnlyList<string> terms,
        bool ignoreCase)
    {
        if (terms.Count == 0) return query;

        var parameter = selector.Parameters[0];
        Expression source = selector.Body;
        if (ignoreCase)
        {
            source = Expression.Call(source, nameof(string.ToLower), Type.EmptyTypes);
        }

        Expression? body = null;
        foreach (var term in terms)
        {
            var contains = Expression.Call(
                source,
                nameof(string.Contains),
                Type.EmptyTypes,
                Expression.Constant(term));
            body = body is null ? contains : Expression.OrElse(body, contains);
        }

        var predicate = Expression.Lambda<Func<T, bool>>(body!, parameter);
        return query.Where(predicate);
    }
}
