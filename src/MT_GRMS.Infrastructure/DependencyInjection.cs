using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MT_GRMS.Application.Admin.Repositories;
using MT_GRMS.Application.Auth;
using MT_GRMS.Application.Batches;
using MT_GRMS.Application.Branches;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Catalog;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.HR.Employees;
using MT_GRMS.Application.HR.ShiftConfigs;
using MT_GRMS.Application.HR.AttendancePolicies;
using MT_GRMS.Application.HR.Payslips;
using MT_GRMS.Application.HR.Schedules;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.PurchaseOrders.Dispatch;
using MT_GRMS.Application.Suppliers;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using MT_GRMS.Infrastructure.Services;
using MT_GRMS.Infrastructure.Services.Printer;
using MT_GRMS.Infrastructure.Workers;

namespace MT_GRMS.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructureServices(
        this IServiceCollection services,
        IConfiguration configuration,
        bool allowInMemory = true)
    {
        var connectionString = Environment.GetEnvironmentVariable("DB_CONNECTION_STRING")
            ?? Environment.GetEnvironmentVariable("DATABASE_URL")
            ?? configuration["DATABASE_URL"]
            ?? configuration.GetConnectionString("DefaultConnection")
            ?? Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");

        if (!allowInMemory && string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("PostgreSQL connection is required in Production.");

        if (!string.IsNullOrWhiteSpace(connectionString) &&
            (connectionString.StartsWith("postgres://") || connectionString.StartsWith("postgresql://")))
        {
            connectionString = ParsePostgreSqlUri(connectionString);
        }

        services.AddDbContext<AppDbContext>(options =>
        {
            options.ConfigureWarnings(w => w.Ignore(CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning));

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                options.UseInMemoryDatabase("MT_GRMS_DevDb");
            }
            else
            {
                options.UseNpgsql(connectionString, npgsqlOptions =>
                {
                    npgsqlOptions.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName);
                });
            }
        });

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.WriteLine("[MT-GRMS] Database: InMemory.");
        }
        else
        {
            var isNeon = connectionString.Contains("neon.tech", StringComparison.OrdinalIgnoreCase);
            var hostInfo = connectionString.Split(';').FirstOrDefault() ?? "PostgreSQL";
            Console.WriteLine($"[MT-GRMS] Database: {(isNeon ? "Neon Cloud PostgreSQL" : "PostgreSQL Local")} ({hostInfo})");
        }

        // Đăng ký Unit of Work & Repositories
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped(typeof(IRepository<>), typeof(GenericRepository<>));

        // Đăng ký Repository cụ thể cho từng module
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<Application.Notifications.INotificationRepository, NotificationRepository>();
        services.AddMemoryCache();
        services.AddSingleton<IRegistrationOtpStore, RegistrationOtpStore>();
        services.AddScoped<Application.SaaS.Services.ITrialOnboardingBackfillService, Services.TrialOnboardingBackfillService>();
        services.AddScoped<IInventoryRepository, InventoryRepository>();
        services.AddScoped<Application.Transfers.ITransferRepository, TransferRepository>();
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<Application.PosShifts.IShiftRepository, ShiftRepository>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IProductPriceHistoryRepository, ProductPriceHistoryRepository>();
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IProductUnitRepository, ProductUnitRepository>();
        services.AddScoped<IBatchRepository, BatchRepository>();
        services.AddScoped<ICashbookRepository, CashbookRepository>();
        services.AddScoped<Application.BusinessDays.IBusinessDayClosingRepository, BusinessDayClosingRepository>();
        services.AddScoped<Application.Expenses.IExpenseRepository, ExpenseRepository>();
        services.AddScoped<Application.Debt.ICustomerDebtRepository, CustomerDebtRepository>();
        services.AddScoped<Application.Reports.IPnLReportRepository, PnLReportRepository>();
        services.AddScoped<Application.FinanceOverview.IFinanceOverviewRepository, FinanceOverviewRepository>();
        services.AddScoped<Application.Reports.IStoreOwnerDashboardService, StoreOwnerDashboardService>();
        services.AddScoped<Application.Tax.IHouseholdTaxRepository, HouseholdTaxRepository>();
        services.AddScoped<Application.Tax.ITaxExportService, Services.TaxExportService>();
        services.AddScoped<Application.Tax.ITaxPeriodLockGuard, Services.Tax.TaxPeriodLockGuard>();
        services.AddScoped<ISupplierRepository, SupplierRepository>();
        services.AddScoped<IBranchRepository, BranchRepository>();
        services.AddScoped<IBranchProductRepository, BranchProductRepository>();
        services.AddScoped<MT_GRMS.Application.PurchaseOrders.IPurchaseOrderRepository, PurchaseOrderRepository>();
        services.AddScoped<MT_GRMS.Application.PurchaseOrders.IMatrixExcelImportService, Services.MatrixExcelImportService>();
        services.AddScoped<MT_GRMS.Application.GoodsReceipts.IGoodsReceiptRepository, GoodsReceiptRepository>();
        services.AddScoped<MT_GRMS.Application.SupplierReturns.ISupplierReturnRepository, SupplierReturnRepository>();
        services.AddScoped<MT_GRMS.Application.Stocktakes.IStocktakeRepository, StocktakeRepository>();
        services.AddScoped<MT_GRMS.Application.Repacks.IRepackRepository, RepackRepository>();
        services.AddScoped<Application.Promotions.IPromotionRepository, PromotionRepository>();
        services.AddScoped<IEmployeeRepository, EmployeeRepository>();
        services.AddScoped<IShiftConfigRepository, ShiftConfigRepository>();
        services.AddScoped<IScheduleRepository, ScheduleRepository>();
        services.AddScoped<IScheduleApprovalRequestRepository, ScheduleApprovalRequestRepository>();
        services.AddScoped<IPayslipRepository, PayslipRepository>();
        services.AddScoped<ISubscriptionPlanRepository, SubscriptionPlanRepository>();
        services.AddScoped<TenantSubscriptionService>();
        services.AddScoped<ITenantRepository, TenantRepository>();
        services.AddScoped<IMasterProductRepository, MasterProductRepository>();
        services.AddScoped<Application.Admin.Services.IMasterCatalogExcelService, Services.MasterCatalogExcelService>();
        services.AddScoped<Application.Admin.Services.IPlatformSettingService, Services.PlatformSettingService>();

        // Đăng ký dịch vụ máy in nhiệt hóa đơn POS-58 (khổ in 43mm siêu thị mini)
        services.AddScoped<IThermalPrintService, ThermalPrintService>();

        // Cấu hình & Đăng ký dịch vụ lưu trữ đám mây Cloudinary
        services.Configure<CloudinarySettings>(configuration.GetSection(CloudinarySettings.SectionName));
        services.AddScoped<ICloudinaryService, CloudinaryService>();

        // Supplier order Excel + email + local storage + package
        services.AddScoped<IFileStorage, LocalFileStorage>();
        services.AddScoped<ISupplierOrderExcelGenerator, SupplierOrderExcelGenerator>();
        services.AddScoped<ISupplierProductExcelService, Services.SupplierProductExcelService>();
        services.AddScoped<IBranchProductExcelService, Services.BranchProductExcelService>();
        services.AddScoped<Application.Catalog.IProductExcelService, Services.ProductExcelService>();
        services.AddScoped<MT_GRMS.Application.Inventory.SupplierVisits.ISupplierDirectVisitService, Services.SupplierDirectVisitService>();
        services.AddScoped<ISupplierOrderEmailSender, SmtpSupplierOrderEmailSender>();
        services.AddScoped<ISupplierDispatchPackageService, SupplierDispatchPackageService>();
        services.AddHostedService<SupplierOrderDispatchWorker>();
        services.AddHostedService<BusinessNotificationWorker>();
        services.AddHostedService<ExpenseReminderWorker>();
        services.AddHostedService<OperationalReminderWorker>();
        services.AddHostedService<PendingPaymentExpirationWorker>();

        // Cấu hình SePay & Dịch vụ Ví gian hàng
        services.Configure<MT_GRMS.Application.Common.SePaySettings>(configuration.GetSection(MT_GRMS.Application.Common.SePaySettings.SectionName));
        services.AddScoped<MT_GRMS.Application.SaaS.Services.IWalletService, Services.WalletService>();

        // Cấu hình Email & Dịch vụ gửi thư điện tử OTP (Đăng nhập 2FA, Đăng ký & Khôi phục mật khẩu)
        services.Configure<EmailSettings>(configuration.GetSection(EmailSettings.SectionName));
        services.AddScoped<IEmailService, EmailService>();

        return services;
    }

    private static string ParsePostgreSqlUri(string uriString)
    {
        try
        {
            var uri = new Uri(uriString);
            var userInfo = uri.UserInfo.Split(':');
            var username = userInfo.Length > 0 ? Uri.UnescapeDataString(userInfo[0]) : "";
            var password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "";
            var host = uri.Host;
            var port = uri.Port > 0 ? uri.Port : 5432;
            var database = uri.AbsolutePath.Trim('/');

            return $"Host={host};Port={port};Database={database};Username={username};Password={password};SSL Mode=Require;Trust Server Certificate=true;";
        }
        catch
        {
            return uriString;
        }
    }
}
