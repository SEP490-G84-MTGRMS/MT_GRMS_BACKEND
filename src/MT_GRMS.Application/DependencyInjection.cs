using System.Reflection;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using MT_GRMS.Application.Admin.Services;
using MT_GRMS.Application.Auth;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Catalog;
using MT_GRMS.Application.HR.Employees;
using MT_GRMS.Application.HR.ShiftConfigs;
using MT_GRMS.Application.HR.AttendancePolicies;
using MT_GRMS.Application.HR.Schedules;
using MT_GRMS.Application.Inventory;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.Transfers;

namespace MT_GRMS.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        // 1. Tự động đăng ký toàn bộ FluentValidation Validators trong assembly
        services.AddValidatorsFromAssembly(Assembly.GetExecutingAssembly());

        // 2. Đăng ký các Service nghiệp vụ theo từng chức năng (Feature Services)
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IInventoryService, InventoryService>();
        services.AddScoped<ITransferService, TransferService>();
        services.AddScoped<IOrderService, OrderService>();
        services.AddScoped<Finance.Payments.IPosPaymentService, Finance.Payments.PosPaymentService>();
        services.AddScoped<PosShifts.IShiftService, PosShifts.ShiftService>();
        services.AddScoped<ICatalogService, CatalogService>();
        services.AddScoped<ICategoryService, CategoryService>();
        services.AddScoped<IProductUnitService, ProductUnitService>();
        services.AddScoped<Productions.IProductionService, Productions.ProductionService>();
        services.AddScoped<ICashbookService, CashbookService>();
        services.AddScoped<Finance.FinanceAccounts.IFinanceAccountService, Finance.FinanceAccounts.FinanceAccountService>();
        services.AddScoped<Debt.ICustomerDebtService, Debt.CustomerDebtService>();
        services.AddScoped<Reports.IStoreOwnerDashboardService, Reports.StoreOwnerDashboardService>();
        services.AddScoped<Tax.ITaxPeriodLockGuard, Tax.TaxPeriodLockGuard>();
        services.AddScoped<Tax.IHouseholdTaxService, Tax.HouseholdTaxService>();
        services.AddScoped<Tax.IEInvoiceService, Tax.EInvoiceService>();
        services.AddScoped<Suppliers.ISupplierService, Suppliers.SupplierService>();
        services.AddScoped<GoodsReceipts.IGoodsReceiptService, GoodsReceipts.GoodsReceiptService>();
        services.AddScoped<GoodsReceipts.IGoodsReceiptReturnService, GoodsReceipts.GoodsReceiptReturnService>();
        services.AddScoped<Branches.IBranchService, Branches.BranchService>();
        services.AddScoped<Branches.IBranchProductService, Branches.BranchProductService>();
        services.AddScoped<Stocktakes.IStocktakeService, Stocktakes.StocktakeService>();
        services.AddScoped<Promotions.IPromotionService, Promotions.PromotionService>();
        services.AddScoped<Promotions.ILoyaltyService, Promotions.LoyaltyService>();
        services.AddScoped<IEmployeeService, EmployeeService>();
        services.AddScoped<IShiftConfigService, ShiftConfigService>();
        services.AddScoped<IBranchAttendancePolicyService, BranchAttendancePolicyService>();
        services.AddScoped<IScheduleService, ScheduleService>();
        services.AddScoped<IScheduleApprovalService, ScheduleApprovalService>();
        services.AddScoped<HR.WorkShifts.IEmployeeWorkShiftService, HR.WorkShifts.EmployeeWorkShiftService>();
        services.AddScoped<HR.Payslips.IPayslipService, HR.Payslips.PayslipService>();
        services.AddScoped<Notifications.INotificationService, Notifications.NotificationService>();
        services.AddScoped<Notifications.NotificationOutbox>();
        services.AddScoped<Common.Interfaces.IAuditLogService, AuditLogs.AuditLogService>();

        // 3. Đăng ký các Service cho Master Admin Portal & SaaS
        services.AddScoped<ISubscriptionPlanService, SubscriptionPlanService>();
        services.AddScoped<ITenantService, TenantService>();
        services.AddScoped<TenantProvisioningService>();
        services.AddScoped<IAdminDashboardService, AdminDashboardService>();
        services.AddScoped<SaaS.Services.IWalletService, SaaS.Services.WalletService>();
        services.AddScoped<SaaS.Services.ITenantSubscriptionService, SaaS.Services.TenantSubscriptionService>();
        services.AddScoped<SaaS.Services.TenantSubscriptionService>();
        services.AddScoped<SaaS.Services.ITrialOnboardingBackfillService, SaaS.Services.TrialOnboardingBackfillService>();

        return services;
    }
}
