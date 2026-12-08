using System.Reflection;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.GoodsReceipts;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Entities.System;

namespace MT_GRMS.Infrastructure.Persistence;

/// <summary>
/// AppDbContext trung tâm quản lý toàn bộ 34+ bảng thực thể của MT_GRMS
/// </summary>
public partial class AppDbContext : DbContext
{
    private readonly ITenantContext? _tenantContext;

    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenantContext)
        : base(options)
    {
        _tenantContext = tenantContext;
    }

    // 1. Phân hệ SaaS & Multi-Tenancy (6 bảng)
    public virtual DbSet<SubscriptionPlan> SubscriptionPlans { get; set; } = null!;
    public virtual DbSet<Tenant> Tenants { get; set; } = null!;
    public virtual DbSet<User> Users { get; set; } = null!;
    public virtual DbSet<TenantUser> TenantUsers { get; set; } = null!;
    public virtual DbSet<AuditLog> AuditLogs { get; set; } = null!;
    public virtual DbSet<WalletTransaction> WalletTransactions { get; set; } = null!;
    public virtual DbSet<MT_GRMS.Domain.Entities.SaaS.PlatformSetting> PlatformSettings { get; set; } = null!;

    // 2. Phân hệ Catalog & Hàng hóa
    public virtual DbSet<Category> Categories { get; set; } = null!;
    public virtual DbSet<Product> Products { get; set; } = null!;
    public virtual DbSet<ProductUnit> ProductUnits { get; set; } = null!;
    public virtual DbSet<ProductComponent> ProductComponents { get; set; } = null!;

    // 3. Phân hệ Chi nhánh, Kho & Điều chuyển (tồn theo lô)
    public virtual DbSet<Branch> Branches { get; set; } = null!;
    public virtual DbSet<BranchStock> BranchStocks { get; set; } = null!;
    public virtual DbSet<Transfer> Transfers { get; set; } = null!;
    public virtual DbSet<TransferDetail> TransferDetails { get; set; } = null!;
    public virtual DbSet<Stocktake> Stocktakes { get; set; } = null!;
    public virtual DbSet<StocktakeDetail> StocktakeDetails { get; set; } = null!;
    public virtual DbSet<ProductionOrder> ProductionOrders { get; set; } = null!;
    public virtual DbSet<ProductionOrderDetail> ProductionOrderDetails { get; set; } = null!;

    // 4. Phân hệ Nhà cung cấp & Nhập kho trực tiếp (GRN)
    public virtual DbSet<Domain.Entities.Supplier.Supplier> Suppliers { get; set; } = null!;
    public virtual DbSet<SupplierDebtHistory> SupplierDebtHistories { get; set; } = null!;
    public virtual DbSet<GoodsReceipt> GoodsReceipts { get; set; } = null!;
    public virtual DbSet<GoodsReceiptDetail> GoodsReceiptDetails { get; set; } = null!;
    public virtual DbSet<GoodsReceiptReturn> GoodsReceiptReturns { get; set; } = null!;
    public virtual DbSet<GoodsReceiptReturnDetail> GoodsReceiptReturnDetails { get; set; } = null!;
    public virtual DbSet<OutboxMessage> OutboxMessages { get; set; } = null!;
    public virtual DbSet<Notification> Notifications { get; set; } = null!;

    // 5. Phân hệ Khách hàng, Khuyến mãi & Bán lẻ POS (6 bảng; cấu hình tích điểm đã gộp vào Tenants)
    public virtual DbSet<Customer> Customers { get; set; } = null!;
    public virtual DbSet<Promotion> Promotions { get; set; } = null!;
    public virtual DbSet<PromotionCondition> PromotionConditions { get; set; } = null!;
    public virtual DbSet<VoucherCode> VoucherCodes { get; set; } = null!;
    public virtual DbSet<Domain.Entities.Sales.Order> Orders { get; set; } = null!;
    public virtual DbSet<OrderDetail> OrderDetails { get; set; } = null!;

    // 6. Phân hệ Tài chính, Sổ quỹ & Chi phí (FE-07, FE-17) - Đã hợp nhất FinanceAccounts
    public virtual DbSet<CashbookEntry> CashbookEntries { get; set; } = null!;
    public virtual DbSet<FinanceAccount> FinanceAccounts { get; set; } = null!;
    public virtual DbSet<ShiftZReport> ShiftZReports { get; set; } = null!;
    public virtual DbSet<ShiftCashMovement> ShiftCashMovements { get; set; } = null!;
    public virtual DbSet<PaymentTransaction> PaymentTransactions { get; set; } = null!;
    public virtual DbSet<IdempotencyRecord> IdempotencyRecords { get; set; } = null!;

    // 7. Customer Debt Module (FE-08) - Đã hợp nhất công nợ vào Customers
    // 8. Household Tax & E-Invoice Module (Tối giản 3NF theo NĐ 141/2026, NĐ 68/2026, TT 152/2025, NĐ 70/2025)
    public virtual DbSet<EInvoice> EInvoices { get; set; } = null!;
    public virtual DbSet<TaxPeriodFiling> TaxPeriodFilings { get; set; } = null!;

    // 9. Phân hệ Nhân sự, Ca kíp & Tiền lương (4 bảng)
    public virtual DbSet<Employee> Employees { get; set; } = null!;
    public virtual DbSet<Payslip> Payslips { get; set; } = null!;
    public virtual DbSet<EmployeeSchedule> EmployeeSchedules { get; set; } = null!;
    public virtual DbSet<ScheduleApprovalRequest> ScheduleApprovalRequests { get; set; } = null!;
    public virtual DbSet<ShiftConfig> ShiftConfigs { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Tự động nạp toàn bộ Configurations trong assembly Infrastructure
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // Tắt toàn bộ Cascade Delete ở mức Database để tránh lỗi Multiple Cascade Paths (Error 1785) của SQL Server
        // Dự án áp dụng Soft Delete (IsDeleted) toàn diện nên an toàn 100%
        foreach (var foreignKey in modelBuilder.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()))
        {
            if (foreignKey.DeleteBehavior == DeleteBehavior.Cascade)
            {
                foreignKey.DeleteBehavior = DeleteBehavior.Restrict;
            }
        }

        // Áp dụng Global Query Filter cho toàn bộ thực thể triển khai ITenantEntity
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (typeof(ITenantEntity).IsAssignableFrom(entityType.ClrType))
            {
                var method = typeof(AppDbContext)
                    .GetMethod(nameof(ApplyTenantFilter), BindingFlags.NonPublic | BindingFlags.Instance)?
                    .MakeGenericMethod(entityType.ClrType);
                method?.Invoke(this, [modelBuilder]);
            }
        }

        OnModelCreatingPartial(modelBuilder);
    }

    private void ApplyTenantFilter<T>(ModelBuilder modelBuilder) where T : class, ITenantEntity
    {
        modelBuilder.Entity<T>().HasQueryFilter(e =>
            !e.IsDeleted &&
            e.TenantId == (_tenantContext != null && !string.IsNullOrEmpty(_tenantContext.CurrentTenantId)
                ? _tenantContext.CurrentTenantId
                : "__FAIL_CLOSED_NO_ACTIVE_TENANT__"));
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        => SaveChangesAsync(true, cancellationToken);

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        => SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken, newTenantId: null);

    internal Task<int> SaveNewTenantAsync(Tenant tenant, CancellationToken cancellationToken)
    {
        if (Entry(tenant).State != EntityState.Added || string.IsNullOrWhiteSpace(tenant.Id))
        {
            throw new InvalidOperationException("Chỉ áp dụng khi đang tạo gian hàng mới.");
        }

        // Provisioning rows already assigned to the new store must keep that tenant ID.
        return SaveChangesAsync(true, cancellationToken, tenant.Id);
    }

    private Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken, string? newTenantId)
    {
        RevokeChangedIdentitySessions();
        ApplyAuditAndTenantInfo(newTenantId);
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public override int SaveChanges()
        => SaveChanges(true);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RevokeChangedIdentitySessions();
        ApplyAuditAndTenantInfo();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    private void RevokeChangedIdentitySessions()
    {
        ChangeTracker.DetectChanges();
        var affected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in ChangeTracker.Entries().ToArray())
        {
            bool Changed(params string[] names) => entry.State == EntityState.Modified && entry.Properties.Any(p =>
                names.Contains(p.Metadata.Name) && p.IsModified && !Equals(p.OriginalValue, p.CurrentValue));

            if (entry.Entity is User user && Changed(nameof(User.IsAdmin), nameof(User.IsActive),
                nameof(User.PasswordHash)))
                affected.Add(user.Id);

            if (entry.Entity is TenantUser membership && (entry.State == EntityState.Deleted ||
                Changed(nameof(TenantUser.Role), nameof(TenantUser.IsActive))))
                affected.Add(membership.UserId);

            if (entry.Entity is Employee employee && (entry.State == EntityState.Deleted ||
                Changed(nameof(Employee.BranchId), nameof(Employee.TenantId), nameof(Employee.UserId), nameof(Employee.Status), nameof(Employee.IsDeleted))))
            {
                if (!string.IsNullOrWhiteSpace(employee.UserId)) affected.Add(employee.UserId);
                var previousUserId = entry.Property(nameof(Employee.UserId)).OriginalValue as string;
                if (!string.IsNullOrWhiteSpace(previousUserId)) affected.Add(previousUserId);
            }
        }

        foreach (var id in affected)
        {
            var user = Users.Local.FirstOrDefault(u => u.Id == id) ?? Users.IgnoreQueryFilters().SingleOrDefault(u => u.Id == id);
            if (user == null || Entry(user).State == EntityState.Deleted) continue;
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.RefreshToken = null;
            user.RefreshTokenExpiryTime = null;
        }
    }

    private void ApplyAuditAndTenantInfo(string? newTenantId = null)
    {
        foreach (var userEntry in ChangeTracker.Entries<User>())
        {
            if (userEntry.State is EntityState.Added or EntityState.Modified)
            {
                if (!string.IsNullOrWhiteSpace(userEntry.Entity.Email))
                {
                    userEntry.Entity.NormalizedEmail = userEntry.Entity.Email.Trim().ToLowerInvariant();
                }

                if (string.IsNullOrWhiteSpace(userEntry.Entity.NormalizedPhone) &&
                    !string.IsNullOrWhiteSpace(userEntry.Entity.Phone))
                {
                    userEntry.Entity.NormalizedPhone = userEntry.Entity.Phone.Trim();
                }
            }
        }

        var tenantId = _tenantContext?.CurrentTenantId;

        foreach (var entry in ChangeTracker.Entries<ITenantEntity>())
        {
            if (entry.Entity is CashbookEntry)
            {
                if (entry.State == EntityState.Deleted)
                {
                    throw new InvalidOperationException($"Cấm xóa thực thể sổ cái tài chính bất biến: {entry.Entity.GetType().Name}. Vui lòng sử dụng bút toán đảo.");
                }
                if (entry.Entity.IsDeleted)
                {
                    throw new InvalidOperationException($"Cấm soft-delete thực thể sổ cái tài chính bất biến: {entry.Entity.GetType().Name}. Vui lòng sử dụng bút toán đảo.");
                }
                if (entry.State == EntityState.Modified)
                {
                    throw new InvalidOperationException($"Cấm chỉnh sửa (Modified) thực thể sổ cái tài chính bất biến: {entry.Entity.GetType().Name}. Sổ cái chỉ hỗ trợ cơ chế append-only và điều chỉnh qua bút toán đảo.");
                }
            }
            else if (entry.Entity is EInvoice)
            {
                var origStatus = entry.Property(nameof(EInvoice.SubmissionStatus)).OriginalValue;
                if (origStatus is MT_GRMS.Domain.Enums.EInvoiceSubmissionStatus submitted &&
                    submitted == MT_GRMS.Domain.Enums.EInvoiceSubmissionStatus.Submitted &&
                    (entry.State == EntityState.Deleted || entry.Entity.IsDeleted || entry.State == EntityState.Modified))
                {
                    throw new InvalidOperationException("Hóa đơn điện tử đã nộp không thể sửa hoặc xóa; mọi sai sót phải lập hóa đơn điều chỉnh.");
                }
            }

            // Case T19: Cấm xóa vật lý hoặc soft-delete trực tiếp phiếu trả hàng nhập đã COMPLETED (và chi tiết của nó)
            if (entry.Entity is GoodsReceiptReturn returnDoc &&
                string.Equals(returnDoc.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase))
            {
                if (entry.State == EntityState.Deleted || returnDoc.IsDeleted)
                {
                    throw new InvalidOperationException("Cấm xóa hoặc soft-delete trực tiếp phiếu trả hàng nhập đã hoàn tất (COMPLETED).");
                }
            }
            else if (entry.Entity is GoodsReceiptReturnDetail returnDetail &&
                     (entry.State == EntityState.Deleted || returnDetail.IsDeleted))
            {
                throw new InvalidOperationException("Cấm xóa hoặc soft-delete trực tiếp dòng chi tiết của phiếu trả hàng nhập đã hoàn tất.");
            }

            if (entry.State == EntityState.Added)
            {
                // INV-1: Gán TenantId từ ngữ cảnh xác thực, ngăn chặn client ghi đè TenantId (TEN-02)
                if (string.IsNullOrWhiteSpace(entry.Entity.TenantId))
                {
                    entry.Entity.TenantId = !string.IsNullOrWhiteSpace(tenantId) ? tenantId : "default-tenant";
                }
                else if (!string.IsNullOrWhiteSpace(tenantId)
                         && !string.Equals(entry.Entity.TenantId, newTenantId, StringComparison.Ordinal)
                         && _tenantContext?.CurrentUserId != null
                         && _tenantContext.CurrentUserId != Guid.Empty
                         && !string.Equals(_tenantContext.CurrentRole, "ADMIN", StringComparison.OrdinalIgnoreCase))
                {
                    // Đối với user nội bộ của 1 tenant đã đăng nhập (không phải System Admin), ép TenantId theo phiên làm việc để chống IDOR
                    entry.Entity.TenantId = tenantId;
                }

                if (entry.Entity is Customer addedCustomer && (addedCustomer.RowVersion == null || addedCustomer.RowVersion.Length == 0))
                {
                    addedCustomer.RowVersion = Guid.NewGuid().ToByteArray();
                }
                else if (entry.Entity is FinanceAccount addedAccount && (addedAccount.RowVersion == null || addedAccount.RowVersion.Length == 0))
                {
                    addedAccount.RowVersion = Guid.NewGuid().ToByteArray();
                }
                else if (entry.Entity is EInvoice addedEInvoice && (addedEInvoice.RowVersion == null || addedEInvoice.RowVersion.Length == 0))
                {
                    addedEInvoice.RowVersion = Guid.NewGuid().ToByteArray();
                }
                else if (entry.Entity is TaxPeriodFiling addedFiling && (addedFiling.RowVersion == null || addedFiling.RowVersion.Length == 0))
                {
                    addedFiling.RowVersion = Guid.NewGuid().ToByteArray();
                }
            }
            else if (entry.State == EntityState.Modified)
            {
                if (entry.Entity is BranchStock branchStock)
                {
                    // CONC-03: Optimistic Concurrency token increment for BranchStock
                    branchStock.RowVersion++;
                }
                else if (entry.Entity is Transfer modifiedTransfer)
                {
                    modifiedTransfer.RowVersion++;
                }
                else if (entry.Entity is Customer modifiedCustomer)
                {
                    modifiedCustomer.RowVersion = Guid.NewGuid().ToByteArray();
                }
                else if (entry.Entity is FinanceAccount modifiedAccount)
                {
                    modifiedAccount.RowVersion = Guid.NewGuid().ToByteArray();
                }
                else if (entry.Entity is EInvoice modifiedEInvoice)
                {
                    modifiedEInvoice.RowVersion = Guid.NewGuid().ToByteArray();
                }
                else if (entry.Entity is TaxPeriodFiling modifiedFiling)
                {
                    modifiedFiling.RowVersion = Guid.NewGuid().ToByteArray();
                }
            }
        }

        foreach (var entry in ChangeTracker.Entries<IAuditableEntity>())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.CreatedAt == default)
                {
                    entry.Entity.CreatedAt = DateTime.UtcNow;
                }
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAt = DateTime.UtcNow;
            }
        }

        NormalizeLocalDateTimesForPersistence();
    }

    // Ngăn Npgsql (EnableLegacyTimestampBehavior) ghi ngược DateTimeKind.Local đọc từ cột timestamptz thành giờ trần +00 gây cộng dồn +7h mỗi lần cập nhật
    private void NormalizeLocalDateTimesForPersistence()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            foreach (var property in entry.Properties)
            {
                if (entry.State == EntityState.Modified && !property.IsModified)
                {
                    continue;
                }

                if (property.CurrentValue is DateTime dt && dt.Kind == DateTimeKind.Local)
                {
                    property.CurrentValue = dt.ToUniversalTime();
                }
            }
        }
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
