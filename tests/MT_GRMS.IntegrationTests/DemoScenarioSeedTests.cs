using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;

namespace MT_GRMS.IntegrationTests;

public class DemoScenarioSeedTests
{
    [Fact]
    public async Task Seed_CreatesConsistentScenarios_AndPreservesChangesOnSecondRun()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var tenantContext = new TenantContext();
        await using var db = new AppDbContext(options, tenantContext);
        await DbInitializer.SeedDemoAsync(db);
        Assert.Equal(1, await db.Users.CountAsync(u => u.IsAdmin));
        Assert.Equal(8, await db.Tenants.CountAsync());
        Assert.Equal(12, await db.Branches.IgnoreQueryFilters().CountAsync());
        Assert.Equal(33, await db.Employees.IgnoreQueryFilters().CountAsync());
        Assert.Equal(77, await db.Orders.IgnoreQueryFilters().CountAsync());
        Assert.Equal(77, await db.Orders.IgnoreQueryFilters().Select(o => o.OrderCode).Distinct().CountAsync());
        var pro = await db.Tenants.SingleAsync(t => t.Id == "thviet-demo-pro-extra");
        Assert.Equal("PRO", pro.CurrentPlan);
        Assert.Equal(1, pro.ExtraBranches);
        var trial = await db.Tenants.SingleAsync(t => t.Id == "thviet-demo-trial");
        Assert.Equal(TimeSpan.FromDays(3), trial.TrialExpiresAt - trial.TrialStartedAt);
        Assert.Null((await db.Tenants.SingleAsync(t => t.Id == "thviet-demo-new")).CurrentPlan);
        Assert.Equal(6, await db.WalletTransactions.CountAsync(t => t.Type == "PURCHASE_PLAN"));
        foreach (var tenant in await db.Tenants.ToListAsync())
        {
            var transactions = await db.WalletTransactions.Where(t => t.TenantId == tenant.Id).OrderBy(t => t.CreatedAt).ToListAsync();
            decimal balance = 0;
            foreach (var transaction in transactions)
            {
                Assert.Equal(balance, transaction.BalanceBefore);
                balance += transaction.Type == "TOPUP" ? transaction.Amount : -transaction.Amount;
                Assert.Equal(balance, transaction.BalanceAfter);
            }
            Assert.Equal(tenant.WalletBalance, balance);
        }
        pro.Name = "Tên cửa hàng đã sửa";
        var editedReceipt = await db.GoodsReceipts.IgnoreQueryFilters().SingleAsync(r => r.Code == "DM-PRO-NHAP-1-APPROVED-GRN");
        editedReceipt.Note = "Phiếu đã được chỉnh trong buổi demo";
        var plan = await db.SubscriptionPlans.SingleAsync(p => p.PlanCode == "PRO");
        plan.PriceMonthly = 300000;
        await db.SaveChangesAsync();
        await DbInitializer.SeedDemoAsync(db);
        Assert.Equal(8, await db.Tenants.CountAsync());
        Assert.Equal(77, await db.Orders.IgnoreQueryFilters().CountAsync());
        Assert.Equal("Tên cửa hàng đã sửa", pro.Name);
        Assert.Equal(300000, plan.PriceMonthly);
        await db.Entry(editedReceipt).ReloadAsync();
        Assert.Equal("Phiếu đã được chỉnh trong buổi demo", editedReceipt.Note);

        const string purchasingTenant = "thviet-demo-pro";
        var branches = await db.Branches.IgnoreQueryFilters().Where(b => b.TenantId == purchasingTenant)
            .OrderBy(b => b.BranchCode).ToListAsync();
        tenantContext.SetContext(purchasingTenant, Guid.Empty, branches[0].Id);
        Assert.Equal(5, await db.Products.CountAsync());
        Assert.Equal(2, await db.Suppliers.CountAsync());
        Assert.Equal(8, await db.PurchaseOrders.CountAsync());
        var supplierA = await db.Suppliers.SingleAsync(s => s.Code == "DM-pro-NCC");
        var supplierB = await db.Suppliers.SingleAsync(s => s.Code == "DM-PRO-NHAP-B");
        var matrix = new PurchaseOrderRepository(db, tenantContext);
        var supplierARows = await matrix.GetMatrixProductsAsync(branches[0].Id, supplierA.Id);
        Assert.Equal(2, supplierARows.Count);
        Assert.Single(supplierARows.Where(row => row.IsRowDisabled));
        Assert.Single(await matrix.GetMatrixProductsAsync(branches[0].Id, supplierB.Id));
        Assert.Empty(await matrix.GetMatrixProductsAsync(branches[1].Id, supplierB.Id));
        var draft = await matrix.GetDraftMatrixPoAsync(branches[0].Id, supplierA.Id, DateTime.Today);
        Assert.Equal(3m, Assert.Single(draft!.Details).EmployeeQty);
        Assert.Equal(2, await db.PurchaseOrders.CountAsync(p => p.SupplierId == supplierA.Id && p.Status == "PENDING_APPROVAL"));

        var receipts = await db.GoodsReceipts.Include(r => r.Lines).ThenInclude(l => l.BranchStock)
            .Include(r => r.PurchaseOrder).Where(r => r.SupplierId == supplierA.Id).ToListAsync();
        Assert.Equal(4, receipts.Count);
        foreach (var receipt in receipts)
        {
            var line = Assert.Single(receipt.Lines);
            Assert.Equal(receipt.BranchId, receipt.PurchaseOrder!.BranchId);
            if (receipt.Status == "COMPLETED")
            {
                Assert.Equal(24m, line.BranchStock!.QuantityOnHand);
                Assert.Equal(receipt.BranchId, line.BranchStock.BranchId);
            }
            else
            {
                Assert.Equal("APPROVED", receipt.PurchaseOrder.Status);
                Assert.Null(line.BranchStockId);
            }
        }
    }
}
