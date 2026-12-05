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

    /// <summary>Kiểm tra mọi tham chiếu, kể cả chứng từ đã xóa mềm, để giữ nguyên lịch sử nghiệp vụ.</summary>
    public async Task<string?> GetDeletionBlockReasonAsync(Guid supplierId, CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.CurrentTenantId;
        var receipts = _context.GoodsReceipts.IgnoreQueryFilters()
            .Where(g => g.TenantId == tenantId && g.SupplierId == supplierId);

        if (await receipts.AnyAsync(g => !g.IsDeleted && g.Status == "DRAFT", cancellationToken))
            return "Nhà cung cấp đang được chọn trên phiếu nhập nháp. Hãy xóa phiếu nháp hoặc chọn nhà cung cấp khác trước.";

        if (await receipts.AnyAsync(g => g.Status != "DRAFT", cancellationToken))
            return "Nhà cung cấp đã có chứng từ nhập hàng. Hãy chuyển sang Ngừng hoạt động để giữ lịch sử.";

        if (await _context.SupplierDebtHistories.IgnoreQueryFilters()
            .AnyAsync(h => h.TenantId == tenantId && h.SupplierId == supplierId, cancellationToken))
            return "Nhà cung cấp đã có lịch sử công nợ hoặc thanh toán, kể cả khi dư nợ bằng 0. Hãy chuyển sang Ngừng hoạt động.";

        if (await _context.BranchStocks.IgnoreQueryFilters()
            .AnyAsync(s => s.TenantId == tenantId && s.SupplierId == supplierId, cancellationToken)
            || await _context.StocktakeDetails.IgnoreQueryFilters()
                .AnyAsync(s => s.TenantId == tenantId && s.SupplierId == supplierId, cancellationToken))
            return "Nhà cung cấp đã được sử dụng trong dữ liệu tồn kho hoặc kiểm kê. Hãy chuyển sang Ngừng hoạt động.";

        return null;
    }

    /// <summary>Nhận DbContext và tenant hiện tại để truy vấn dữ liệu nhà cung cấp.</summary>
    public SupplierRepository(AppDbContext context, ITenantContext tenantContext) : base(context)
    {
        _tenantContext = tenantContext;
    }

    /// <summary>Chỉ lấy giao dịch của chi nhánh sở hữu hồ sơ; không gộp phiếu nhập của chi nhánh khác.</summary>
    private IQueryable<SupplierDebtHistory> ScopedLedgers()
    {
        return _context.SupplierDebtHistories.Where(l =>
            l.Supplier != null &&
            ((l.BranchId != null && l.BranchId == l.Supplier.BranchId) ||
             (l.BranchId == null && l.GoodsReceipt != null && l.GoodsReceipt.BranchId == l.Supplier.BranchId)));
    }

    /// <summary>Chuẩn hóa các số cũ trước khi so sánh; index database bảo vệ các request ghi đồng thời.</summary>
    public async Task<bool> ExistsByPhoneAsync(string phone, Guid? branchId, Guid? excludeSupplierId = null, CancellationToken cancellationToken = default)
    {
        var phones = await _context.Suppliers.AsNoTracking()
            .Where(s => s.BranchId == branchId && (!excludeSupplierId.HasValue || s.Id != excludeSupplierId.Value))
            .Select(s => s.Phone).ToListAsync(cancellationToken);
        var normalized = MT_GRMS.Domain.Common.VietnamPhoneNumber.Normalize(phone);
        return phones.Any(value => MT_GRMS.Domain.Common.VietnamPhoneNumber.Normalize(value) == normalized);
    }

    /// <summary>MST chỉ duy nhất trong chi nhánh; không chặn tạo cùng NCC ở chi nhánh khác.</summary>
    public Task<bool> ExistsByTaxCodeInBranchAsync(string taxCode, Guid? branchId, Guid? excludeSupplierId = null, CancellationToken cancellationToken = default)
    {
        var normalized = taxCode.Trim().ToLower();
        return _context.Suppliers.AnyAsync(s => s.BranchId == branchId && s.TaxCode != null
            && s.TaxCode.Trim().ToLower() == normalized && (!excludeSupplierId.HasValue || s.Id != excludeSupplierId.Value), cancellationToken);
    }

    /// <summary>Chỉ chấp nhận chi nhánh còn hoạt động và thuộc tenant đang đăng nhập.</summary>
    public Task<bool> IsActiveBranchAsync(Guid branchId, CancellationToken cancellationToken = default)
        => _context.Branches.AnyAsync(b => b.Id == branchId && b.IsActive, cancellationToken);

    /// <summary>Lấy lịch sử công nợ cho các NCC trên trang; repository thực tế nạp kèm phiếu nhập để tính tuổi nợ.</summary>
    public async Task<IReadOnlyList<SupplierDebtHistory>> GetLedgersForSuppliersAsync(
        IReadOnlyCollection<Guid> supplierIds, CancellationToken cancellationToken = default)
    {
        var ledgers = await ScopedLedgers().AsNoTracking()
            .Include(l => l.GoodsReceipt)
            .Where(l => supplierIds.Contains(l.SupplierId))
            .ToListAsync(cancellationToken);
        // Older ledger rows may only reference the receipt through DocNo.
        var codes = ledgers.Where(l => l.GoodsReceipt == null && l.DocType == APDocType.PurchaseInvoice)
            .Select(l => l.DocNo).Distinct().ToArray();
        if (codes.Length > 0)
        {
            var receipts = await _context.GoodsReceipts.AsNoTracking()
                .Where(g => supplierIds.Contains(g.SupplierId) && codes.Contains(g.Code) && g.Status == "COMPLETED")
                .ToListAsync(cancellationToken);
            var byCode = receipts.ToLookup(g => (g.SupplierId, g.Code));
            foreach (var ledger in ledgers.Where(l => l.GoodsReceipt == null && l.DocType == APDocType.PurchaseInvoice))
                ledger.GoodsReceipt = byCode[(ledger.SupplierId, ledger.DocNo)].FirstOrDefault();
        }
        return ledgers;
    }

    /// <summary>Tìm nhà cung cấp theo ID; query filter của DbContext giới hạn tenant và bỏ bản ghi đã xóa mềm.</summary>
    public async Task<Supplier?> GetByIdWithDetailsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var query = _context.Suppliers.Include(s => s.Branch).AsQueryable();
        var branchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, null);
        if (branchId.HasValue) query = query.Where(s => s.BranchId == branchId);
        return await query.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
    }

    /// <summary>Dùng cùng kiểm tra chi nhánh cho mọi luồng lấy NCC theo ID.</summary>
    public override Task<Supplier?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        => GetByIdWithDetailsAsync(id, cancellationToken);

    /// <summary>Kiểm tra mã nhà cung cấp đã tồn tại trong phạm vi dữ liệu tenant hiện tại.</summary>
    public async Task<bool> ExistsByCodeAsync(string code, CancellationToken cancellationToken = default)
    {
        return await _context.Suppliers.AnyAsync(s => s.Code == code, cancellationToken);
    }

    /// <summary>Kiểm tra MST đã tồn tại, có thể bỏ qua NCC đang được cập nhật.</summary>
    public async Task<bool> ExistsByTaxCodeAsync(string taxCode, Guid? excludeSupplierId = null, CancellationToken cancellationToken = default)
    {
        var normalized = taxCode.Trim().ToLower();
        return await _context.Suppliers.AnyAsync(
            s => s.TaxCode != null
                 && s.TaxCode.Trim().ToLower() == normalized
                 && (!excludeSupplierId.HasValue || s.Id != excludeSupplierId.Value),
            cancellationToken);
    }

    /// <summary>PostgreSQL tự nhả khóa theo tenant khi transaction tạo NCC kết thúc.</summary>
    public async Task AcquireCreationLockAsync(CancellationToken cancellationToken = default)
    {
        if (!_context.Database.IsNpgsql()) return;
        if (_context.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Tạo NCC phải chạy trong transaction.");
        var key = $"supplier-create:{_tenantContext.CurrentTenantId}";
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }

    /// <summary>Đếm NCC đã tạo trong ngày UTC của tenant, kể cả bản ghi xóa mềm, để hỗ trợ sinh mã.</summary>
    public async Task<int> CountTodayAsync(CancellationToken cancellationToken = default)
    {
        var today = DateTime.UtcNow.Date;
        return await _context.Suppliers
            .IgnoreQueryFilters()
            .CountAsync(s => s.TenantId == _tenantContext.CurrentTenantId && s.CreatedAt.Date == today, cancellationToken);
    }

    /// <summary>Lọc NCC theo điều kiện, đếm tổng kết quả rồi lấy một trang sắp xếp mới nhất trước.</summary>
    public async Task<(IReadOnlyList<Supplier> Items, int TotalCount)> GetPagedListAsync(
        string? searchTerm,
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
        CancellationToken cancellationToken = default,
        Guid? branchId = null)
    {
        _ = categoryId;
        _ = category;
        _ = productIds;

        var query = _context.Suppliers.Include(s => s.Branch).AsNoTracking();
        if (branchId.HasValue) query = query.Where(s => s.BranchId == branchId);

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

        if (status.HasValue)
        {
            query = query.Where(s => s.Status == status.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderByDescending(s => s.CreatedAt)
            .ThenByDescending(s => s.Id)
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    /// <summary>Lấy gợi ý tìm kiếm theo từ khóa; kết quả gồm các nhóm được repository hỗ trợ.</summary>
    public async Task<SupplierSearchSuggestionsDto> GetSearchSuggestionsAsync(
        string query,
        int limit = 10,
        CancellationToken cancellationToken = default)
    {
        var result = new SupplierSearchSuggestionsDto();
        if (string.IsNullOrWhiteSpace(query)) return result;

        var term = query.Trim().ToLower();
        var supplierQuery = _context.Suppliers.AsNoTracking();
        var branchId = BranchScopeGuard.ResolveEffectiveBranchId(_tenantContext, null);
        if (branchId.HasValue) supplierQuery = supplierQuery.Where(s => s.BranchId == branchId);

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

    /// <summary>Kiểm tra NCC có lịch sử thuộc một loại chứng từ để bảo vệ việc đổi loại NCC.</summary>
    public async Task<bool> HasLedgerTransactionsAsync(Guid supplierId, APDocType docType, CancellationToken cancellationToken = default)
    {
        return await _context.SupplierDebtHistories
            .AnyAsync(l => l.SupplierId == supplierId && l.DocType == docType, cancellationToken);
    }

    /// <summary>Tìm giao dịch đã ghi theo khóa idempotency để tránh cộng hoặc trừ công nợ lần nữa.</summary>
    public async Task<SupplierDebtHistory?> GetLedgerByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
    {
        return await _context.SupplierDebtHistories
            .FirstOrDefaultAsync(l => l.IdempotencyKey == idempotencyKey, cancellationToken);
    }

    /// <summary>Đưa dòng công nợ mới vào DbContext; unit of work sẽ lưu thay đổi xuống database.</summary>
    public async Task AddLedgerAsync(SupplierDebtHistory ledger, CancellationToken cancellationToken = default)
    {
        if (ledger.GoodsReceiptId.HasValue && !await _context.GoodsReceipts.AnyAsync(
            g => g.Id == ledger.GoodsReceiptId && g.SupplierId == ledger.SupplierId && g.BranchId == ledger.BranchId, cancellationToken))
            throw new MT_GRMS.Domain.Exceptions.BusinessException("SUPPLIER_BRANCH_MISMATCH", "Phiếu nhập không thuộc nhà cung cấp và chi nhánh của giao dịch.");
        await _context.SupplierDebtHistories.AddAsync(ledger, cancellationToken);
    }

    /// <summary>Lọc lịch sử theo NCC, khoảng thời gian và loại chứng từ rồi đếm tổng và phân trang.</summary>
    public async Task<(IReadOnlyList<SupplierDebtHistory> Items, int TotalCount)> GetPagedLedgerAsync(
        Guid supplierId,
        DateTime? fromDate,
        DateTime? toDate,
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default,
        APDocType? docType = null)
    {
        var query = ScopedLedgers()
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

    /// <summary>Đếm chứng từ theo tiền tố để hỗ trợ sinh mã phiếu thanh toán.</summary>
    public async Task<int> CountLedgersByDocNoPrefixAsync(string docNoPrefix, CancellationToken cancellationToken = default)
    {
        return await _context.SupplierDebtHistories
            .AsNoTracking()
            .CountAsync(l => l.DocNo.StartsWith(docNoPrefix), cancellationToken);
    }

    /// <summary>Đọc toàn bộ lịch sử của một NCC theo thứ tự thời gian để tính dư nợ và phân bổ thanh toán.</summary>
    public async Task<IReadOnlyList<SupplierDebtHistory>> GetAllLedgersForSupplierAsync(
        Guid supplierId,
        CancellationToken cancellationToken = default)
    {
        return await ScopedLedgers()
            .Where(l => l.SupplierId == supplierId)
            .AsNoTracking()
            .OrderBy(l => l.TransactionDate)
            .ThenBy(l => l.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Lấy ngày đến hạn của các phiếu nhập COMPLETED theo mã chứng từ và nhà cung cấp.</summary>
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

    /// <summary>Lấy lịch sử phiếu nhập không còn DRAFT của NCC, có thể giới hạn chi nhánh và phân trang.</summary>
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

    /// <summary>Ghép điều kiện Contains bằng OR cho các từ khóa trong cùng nhóm lọc.</summary>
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
