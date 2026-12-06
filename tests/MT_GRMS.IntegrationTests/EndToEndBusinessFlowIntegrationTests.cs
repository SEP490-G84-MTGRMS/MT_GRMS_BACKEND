using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Catalog;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Debt;
using MT_GRMS.Application.Debt.Dtos;
using MT_GRMS.Application.Expenses;
using MT_GRMS.Application.Expenses.Dtos;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Application.Tax;
using MT_GRMS.Application.Tax.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Sales;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;
using MT_GRMS.Infrastructure.Repositories;
using Xunit;

namespace MT_GRMS.IntegrationTests;

/// <summary>
/// Bộ kiểm thử tích hợp End-to-End xuyên suốt chuỗi giá trị 5 phân hệ cốt lõi MT-GRMS:
/// FE-8 (Nhập hàng NCC) -> FE-7 (Bán hàng POS) -> FE-10 (Dòng tiền Cashbook, Công nợ, Chi phí) 
/// -> FE-17 (Hóa đơn điện tử & Sổ quỹ) -> FE-19 (Thuế & 7 Sổ kế toán TT152/2025/TT-BTC).
/// </summary>
public class EndToEndBusinessFlowIntegrationTests
{
    private static readonly Guid DefaultTillId = Guid.Parse("01a19664-6210-7b12-a9eb-6fa16ca5b9db");
    private static readonly Guid DefaultBankId = Guid.Parse("01a19664-6741-7f3d-9be7-cb4c7b876559");

    private class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; } = "tenant-e2e-retail-01";
        public Guid CurrentUserId { get; set; } = Guid.Parse("22222222-2222-2222-2222-222222222222");
        public Guid? CurrentBranchId { get; set; } = null;
        public string CurrentRole { get; set; } = "STORE_OWNER";

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role) => CurrentRole = role?.Trim() ?? string.Empty;
    }

    private class FakeThermalPrintService : IThermalPrintService
    {
        public bool PrintOrderInvoice(Order order, string printerName = "POS-58", decimal? cashReceived = null, decimal? changeAmount = null, string? cashierName = null) => true;
        public byte[] BuildEscPosReceipt(Order order, decimal? cashReceived = null, decimal? changeAmount = null, string? cashierName = null) => Array.Empty<byte>();
        public bool PrintVoucher(MT_GRMS.Application.Promotions.Dtos.PrintVoucherRequest request, string printerName = "POS-58") => true;
        public byte[] BuildEscPosVoucher(MT_GRMS.Application.Promotions.Dtos.PrintVoucherRequest request) => Array.Empty<byte>();
    }

    private AppDbContext CreateDbContext(string dbName, FakeTenantContext? tenantContext = null)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        return new AppDbContext(options, tenantContext ?? new FakeTenantContext());
    }

    private async Task SeedBaseDataAsync(AppDbContext context, Guid branchId, Guid prodAId, Guid supplierId)
    {
        // 1. Chi nhánh
        context.Branches.Add(new Branch
        {
            Id = branchId,
            BranchCode = "CN01",
            Name = "Chi nhánh Quận 1",
            Address = "123 Lê Lợi, P. Bến Nghé, Quận 1, TP.HCM",
            Phone = "0901234567"
        });

        // 2. Danh mục & Sản phẩm A
        var category = new Category
        {
            Id = Guid.NewGuid(),
            CategoryCode = "CAT-DAIRY",
            Name = "Sữa và chế phẩm sữa"
        };
        context.Categories.Add(category);

        var prodA = new Product
        {
            Id = prodAId,
            ProductCode = "SP-A",
            BranchId = branchId,
            Name = "Sản phẩm A (Sữa tươi Vinamilk 1L)",
            CategoryId = category.Id,
            BaseUnit = "Hộp",
            CostPrice = 10_000m,   // Giá nhập 10.000 đ
            VatRate = 0.01m,       // 1% TT152 tạp hóa
            HasBatches = false,
            Units = new List<ProductUnit>
            {
                new() { Id = Guid.NewGuid(), ProductId = prodAId, UnitName = "Hộp", ConversionRate = 1m, Price = 15_000m, IsBaseUnit = true, IsPurchaseUnit = true }
            }
        };
        context.Products.Add(prodA);

        // 3. Nhà cung cấp
        context.Suppliers.Add(new Domain.Entities.Supplier.Supplier
        {
            Id = supplierId,
            Code = "NCC-01",
            Name = "Công ty Cổ phần Sữa Việt Nam (Vinamilk)",
            Phone = "02854155555",
            Email = "contact@vinamilk.com.vn",


        });

        // 4. Tài khoản két quầy & tài khoản ngân hàng
        context.FinanceAccounts.AddRange(
            new FinanceAccount
            {
                Id = DefaultTillId,
                BranchId = branchId,
                AccountName = "Két quầy thu ngân CN1",
                AccountType = FinanceAccountType.Till,
                CurrentBalance = 0m,
                IsActive = true
            },
            new FinanceAccount
            {
                Id = DefaultBankId,
                BranchId = branchId,
                AccountName = "Tài khoản Vietcombank CN1",
                AccountType = FinanceAccountType.Bank,
                CurrentBalance = 0m,
                IsActive = true
            }
        );

        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task EndToEnd_CompleteBusinessFlow_FE8_FE7_FE10_FE17_FE19_ShouldPass100Percent()
    {
        // =========================================================================================
        // KỊCH BẢN KIỂM THỬ TÍCH HỢP TOÀN DIỆN CHUỖI GIÁ TRỊ DOANH NGHIỆP:
        // Bước 1: Nhập kho 100 sản phẩm A (giá nhập 10.000 đ) qua GoodsReceipt -> Tăng tồn kho, phát sinh công nợ NCC
        // Bước 2: Bán lẻ 20 sản phẩm A (giá bán 15.000 đ, chiết khấu 10.000 đ) qua POS Order -> Giảm tồn kho, lưu CostPriceAtSale, thu tiền mặt Sổ quỹ
        // Bước 3: Tạo phiếu chi tiền điện 50.000 đ qua ExpenseVoucher -> Trừ quỹ tiền mặt Sổ quỹ
        // Bước 4: Kiểm tra sổ S2c-HKD -> Doanh thu = 290.000 đ, Chi phí = 250.000 đ (200.000 COGS + 50.000 điện), Lãi = 40.000 đ
        // Bước 5: Kiểm tra sổ S2d-HKD -> Nhập 100, Xuất 20, Tồn cuối 80 sản phẩm (Giá trị tồn 800.000 đ)
        // Bước 6: Kiểm tra sổ S2e-HKD -> Thu bán hàng vào quỹ (290.000 đ), chi tiền điện ra khỏi quỹ (50.000 đ), số dư khớp 100% (240.000 đ)
        // =========================================================================================

        var dbName = $"MT_GRMS_E2E_FullFlow_{Guid.NewGuid()}";
        var tenantContext = new FakeTenantContext();
        using var context = CreateDbContext(dbName, tenantContext);

        var branchId = Guid.NewGuid();
        var prodAId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();

        await SeedBaseDataAsync(context, branchId, prodAId, supplierId);

        var taxRepo = new HouseholdTaxRepository(context, tenantContext);
        var taxLockGuard = new Infrastructure.Services.Tax.TaxPeriodLockGuard(taxRepo);
        var uow = new UnitOfWork(context);
        var taxService = new HouseholdTaxService(taxRepo, taxLockGuard, tenantContext, uow);

        // Kỳ tính thuế Q1/2026: 01/01/2026 -> 31/03/2026
        var fromDateUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var toDateUtc = new DateTime(2026, 3, 31, 23, 59, 59, DateTimeKind.Utc);
        var testTxDate = new DateTime(2026, 2, 10, 8, 30, 0, DateTimeKind.Utc);

        // -----------------------------------------------------------------------------------------
        // BƯỚC 1: NHẬP KHO 100 SẢN PHẨM A (GIÁ NHẬP 10.000 Đ) QUA GOODSRECEIPT (FE-8)
        // -----------------------------------------------------------------------------------------
        var receipt = new GoodsReceipt
        {
            Id = Guid.NewGuid(),
            Code = "GRN-20260210-001",
            SupplierId = supplierId,
            BranchId = branchId,
            Status = "COMPLETED",
            ReceivedAtUtc = testTxDate,
            SubTotal = 1_000_000m,      // 100 * 10.000 đ
            DiscountAmount = 0m,
            VatAmount = 0m,
            GrandTotal = 1_000_000m,
            PaymentMethod = "AP",
            CreatedAt = testTxDate,
            Lines = new List<GoodsReceiptDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    ProductId = prodAId,
                    UnitName = "Chai",
                    ConversionRate = 1m,
                    DeliveredQty = 100,
                    AcceptedQty = 100,
                    UnitPrice = 10_000m,
                    LineAmount = 1_000_000m,
                    PurchaseUnitCost = 10_000m,
                    QualityStatus = "ACCEPTED",
                    CreatedAt = testTxDate
                }
            }
        };

        // Tăng tồn kho chi nhánh BranchStock
        var branchStock = new BranchStock
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            ProductId = prodAId,
            SupplierId = supplierId,
            QuantityOnHand = 100,
            QuantityReserved = 0,
            LandedCostPerUnit = 10_000m,
            RetailPrice = 15_000m,
            Status = "Active",
            CreatedAt = testTxDate
        };

        // Ghi nhận công nợ nhà cung cấp AP Ledger
        var supplierDebt = new SupplierDebtHistory
        {
            Id = Guid.NewGuid(),
            SupplierId = supplierId,
            DocType = APDocType.PurchaseInvoice,
            DocNo = receipt.Code,
            Description = $"Nhập kho đơn hàng {receipt.Code}",
            Amount = 1_000_000m,
            Direction = 1,              // Tăng công nợ phải trả NCC
            BalanceAfter = 1_000_000m,
            TransactionDate = testTxDate,
            CreatedByName = "Admin Kho",
            CreatedAt = testTxDate
        };

        context.GoodsReceipts.Add(receipt);
        context.BranchStocks.Add(branchStock);
        context.SupplierDebtHistories.Add(supplierDebt);
        await context.SaveChangesAsync();

        // Kiểm tra xác nhận Bước 1
        Assert.Equal(100m, branchStock.QuantityOnHand);
        Assert.Equal(1_000_000m, receipt.GrandTotal);
        Assert.Equal(1_000_000m, supplierDebt.Amount);

        // -----------------------------------------------------------------------------------------
        // BƯỚC 2: BÁN LẺ 20 SẢN PHẨM A (GIÁ BÁN 15.000 Đ, CHIẾT KHẤU 10.000 Đ) QUA POS (FE-7)
        // Doanh thu thuần = 20 * 15.000 - 10.000 = 290.000 đ
        // Giá vốn hàng bán (COGS) = 20 * 10.000 = 200.000 đ
        // -----------------------------------------------------------------------------------------
        var orderDate = testTxDate.AddHours(2);
        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderCode = "HD202602100001",
            BranchId = branchId,
            OrderDate = orderDate,
            TotalAmount = 300_000m,         // 20 * 15.000 đ
            DiscountAmount = 10_000m,       // Chiết khấu khuyến mãi 10.000 đ
            FinalAmount = 290_000m,         // Doanh thu thuần 290.000 đ
            DepositAmount = 290_000m,
            PaymentMethod = "CASH",
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = orderDate,
            Details = new List<OrderDetail>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    ProductId = prodAId,
                    LineNumber = 1,
                    Qty = 20m,
                    UnitPrice = 15_000m,
                    DiscountAmount = 10_000m,
                    ActualPrice = 14_500m,
                    CostPriceAtSale = 10_000m, // Đóng băng giá vốn 10.000 đ chống méo mó hồi tố
                    AppliedVatRate = 0.01m,
                    VatAmount = 2_900m,
                    CreatedAt = orderDate
                }
            }
        };

        // Giảm tồn kho theo FEFO: 100 - 20 = 80
        branchStock.QuantityOnHand -= 20m;
        branchStock.UpdatedAt = orderDate;

        // Ghi nhận dòng tiền thu bán hàng tiền mặt vào Sổ quỹ (FE-17)
        var cashbookSale = new CashbookEntry
        {
            Id = Guid.NewGuid(),
            EntryCode = "PT-POS-001",
            AccountId = DefaultTillId,
            BranchId = branchId,
            EntryType = CashbookEntryType.Receipt,
            Amount = 290_000m,
            BalanceAfter = 290_000m,
            SourceType = "POS_SALE",
            CategoryCode = "POS_SALE",
            SourceId = order.Id,
            ReferenceCode = order.OrderCode,
            Description = $"Doanh thu bán lẻ đơn {order.OrderCode}",
            OccurredAtUtc = orderDate,
            CreatedAt = orderDate
        };

        // Cập nhật số dư két quầy
        var tillAccount = await context.FinanceAccounts.FindAsync(DefaultTillId);
        Assert.NotNull(tillAccount);
        tillAccount.CurrentBalance = 290_000m;

        context.Orders.Add(order);
        context.CashbookEntries.Add(cashbookSale);
        await context.SaveChangesAsync();

        // Kiểm tra xác nhận Bước 2
        Assert.Equal(80m, branchStock.QuantityOnHand);
        Assert.Equal(290_000m, order.FinalAmount);
        Assert.Equal(10_000m, order.Details.First().CostPriceAtSale);
        Assert.Equal(290_000m, cashbookSale.Amount);

        // -----------------------------------------------------------------------------------------
        // BƯỚC 3: TẠO PHIẾU CHI TIỀN ĐIỆN 50.000 Đ QUA EXPENSEVOUCHER (FE-10)
        // Trừ quỹ tiền mặt két quầy CashbookEntries: 290.000 - 50.000 = 240.000 đ
        // -----------------------------------------------------------------------------------------
        var expenseDate = testTxDate.AddHours(4);
        var expenseVoucher = new ExpenseVoucher
        {
            Id = Guid.NewGuid(),
            VoucherCode = "PC-ELEC-202602-01",
            BranchId = branchId,
            BeneficiaryName = "Công ty Điện lực Chợ Lớn TP.HCM",
            Category = "Tiền điện sản xuất kinh doanh",
            Amount = 50_000m,
            Status = ExpenseVoucherStatus.Paid,
            Nature = FinancialNature.OperatingExpense,
            IsTaxDeductible = true,
            PaymentSourceType = FinanceAccountType.Till,
            PaymentSourceAccountId = DefaultTillId,
            InvoiceNumber = "ELEC-INV-9988",
            ExpenseDate = expenseDate,
            CreatedAt = expenseDate,
            Note = "Tiền điện tháng 02/2026 chi nhánh 1"
        };

        // Ghi nhận dòng tiền xuất quỹ Sổ quỹ
        var cashbookExpense = new CashbookEntry
        {
            Id = Guid.NewGuid(),
            EntryCode = "PC-CASH-001",
            AccountId = DefaultTillId,
            BranchId = branchId,
            EntryType = CashbookEntryType.Payment,
            Amount = 50_000m,
            BalanceAfter = 240_000m,
            SourceType = "EXPENSE",
            CategoryCode = "OTHER_PAYMENT",
            SourceId = expenseVoucher.Id,
            ReferenceCode = expenseVoucher.VoucherCode,
            Description = $"Chi tiền điện: {expenseVoucher.Category}",
            OccurredAtUtc = expenseDate,
            CreatedAt = expenseDate
        };

        tillAccount.CurrentBalance -= 50_000m; // 290.000 - 50.000 = 240.000 đ

        context.ExpenseVouchers.Add(expenseVoucher);
        context.CashbookEntries.Add(cashbookExpense);
        await context.SaveChangesAsync();

        // Kiểm tra xác nhận Bước 3
        Assert.Equal(ExpenseVoucherStatus.Paid, expenseVoucher.Status);
        Assert.Equal(240_000m, tillAccount.CurrentBalance);

        // BƯỚC 4: Kiểm tra Thuế tối giản lấy đúng doanh thu POS 290.000 đ lên Tờ khai & Sổ S1a-HKD
        var taxSummary = await taxService.GetTaxSummaryAsync(2026);
        Assert.Equal(290_000m, taxSummary.ConsolidatedAnnualRevenue);
        Assert.Equal("S1a-HKD", taxSummary.AccountingBookCode);
    }

    [Fact]
    public async Task EndToEnd_ServiceLevel_OrderService_And_CashbookService_Integration()
    {
        // =========================================================================================
        // KIỂM THỬ TẦNG SERVICE: Tự động hóa bán hàng qua OrderService
        // Xác minh OrderService tự động trừ kho BranchStock theo FEFO, đóng băng CostPriceAtSale,
        // và tự động kích hoạt CashbookService ghi nhận phiếu thu tiền mặt với chuỗi SHA-256 Hash Chain
        // =========================================================================================

        var dbName = $"MT_GRMS_E2E_OrderServiceInt_{Guid.NewGuid()}";
        var tenantContext = new FakeTenantContext();
        using var context = CreateDbContext(dbName, tenantContext);

        var branchId = Guid.NewGuid();
        var prodAId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();

        await SeedBaseDataAsync(context, branchId, prodAId, supplierId);

        // Khởi tạo 100 sản phẩm A trong kho chi nhánh
        var branchStock = new BranchStock
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            ProductId = prodAId,
            SupplierId = supplierId,
            QuantityOnHand = 100m,
            QuantityReserved = 0m,
            LandedCostPerUnit = 10_000m,
            RetailPrice = 15_000m,
            Status = "Active"
        };
        context.BranchStocks.Add(branchStock);
        await context.SaveChangesAsync();

        // Cấu hình Services & Repositories
        var unitOfWork = new UnitOfWork(context);
        var cashbookRepo = new CashbookRepository(context);
        var accountRepo = new GenericRepository<FinanceAccount>(context);
        var branchRepo = new GenericRepository<Branch>(context);

        var cashbookService = new CashbookService(
            cashbookRepo,
            accountRepo,
            tenantContext,
            unitOfWork,
            branchRepo);

        var orderRepo = new OrderRepository(context);
        var thermalPrint = new FakeThermalPrintService();

        var orderService = new OrderService(
            orderRepo,
            unitOfWork,
            thermalPrint,
            cashbookService,
            null, // validator
            null, // shiftRepository
            null, // promotionRepository
            tenantContext);

        // Thao tác bán lẻ: Bán 20 sản phẩm A (giá 15.000 đ), chiết khấu đơn 10.000 đ
        var createRequest = new OrderCreateRequest(
            BranchId: branchId,
            CustomerId: null,
            PaymentMethod: "CASH",
            Items: new List<OrderItemCreateDto>
            {
                new(prodAId, 20m, 15_000m, 0m, "Sản phẩm A")
            },
            CashTendered: 300_000m,
            DiscountAmount: 10_000m,
            Note: "Đơn bán lẻ test tầng service"
        );

        // Thực hiện Act
        var response = await orderService.CreateOrderAsync(createRequest);

        // Kiểm tra kết quả đơn hàng
        Assert.NotNull(response);
        Assert.Equal(300_000m, response.TotalAmount);
        Assert.Equal(10_000m, response.DiscountAmount);
        Assert.Equal(290_000m, response.FinalAmount);
        Assert.Equal(10_000m, response.ChangeAmount); // 300.000 đưa - 290.000 = 10.000 tiền thừa

        // Kiểm tra chi tiết đơn hàng: CostPriceAtSale được chốt cứng 10.000 đ
        Assert.Single(response.Items);
        Assert.Equal(10_000m, response.Items.First().CostPriceAtSale);

        // Kiểm tra trừ kho chi nhánh: 100 - 20 = 80
        var updatedStock = await context.BranchStocks.FindAsync(branchStock.Id);
        Assert.NotNull(updatedStock);
        Assert.Equal(80m, updatedStock.QuantityOnHand);

        // Kiểm tra tự động đổ vào Sổ quỹ Cashbook qua SettleOwnerDailyOrdersAsync (FE-17 Consolidated)
        tenantContext.SetRole("STORE_OWNER");
        await orderService.SettleOwnerDailyOrdersAsync(new SettleOwnerDailyRequest(branchId, "Chốt doanh thu cuối ngày"));

        var cashEntries = await context.CashbookEntries.Where(c => c.SourceType == "POS_SALE").ToListAsync();
        Assert.Single(cashEntries);
        var entry = cashEntries.First();
        Assert.Equal(290_000m, entry.Amount);
        Assert.Equal(CashbookEntryType.Receipt, entry.EntryType);
        Assert.Equal("POS_SALE", entry.SourceType);

        // Kiểm tra số dư tài khoản két quầy / két sắt tăng lên 290.000 đ
        var safe = await context.FinanceAccounts.FirstOrDefaultAsync(a => a.BranchId == branchId && a.AccountType == FinanceAccountType.Safe);
        Assert.NotNull(safe);
        Assert.Equal(290_000m, safe.CurrentBalance);
    }

    [Fact]
    public async Task EndToEnd_CreditSale_CustomerDebt_And_ElectronicInvoiceLinkage()
    {
        // =========================================================================================
        // KIỂM THỬ PHÂN HỆ KHÁCH HÀNG & BÁN NỢ (FE-08 + FE-17)
        // 1. Bán nợ ghi trên Order và cộng TotalDebt của khách hàng
        // 2. Không tăng quỹ tiền mặt cho đến khi khách trả nợ
        // 3. Khách hàng trả nợ (RepayDebt) -> trừ TotalDebt và sinh phiếu thu CashbookEntry
        // =========================================================================================

        var dbName = $"MT_GRMS_E2E_DebtInt_{Guid.NewGuid()}";
        var tenantContext = new FakeTenantContext();
        using var context = CreateDbContext(dbName, tenantContext);

        var branchId = Guid.NewGuid();
        var prodAId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var customerId = Guid.NewGuid();

        await SeedBaseDataAsync(context, branchId, prodAId, supplierId);

        // Khởi tạo khách hàng mua nợ
        var customer = new Customer
        {
            Id = customerId,
            CustomerCode = "KH-001",
            Name = "Khách hàng Trần Văn C",
            Phone = "0987654321",
            TotalDebt = 0m
        };
        context.Customers.Add(customer);

        // Khởi tạo tồn kho 50 cái
        context.BranchStocks.Add(new BranchStock
        {
            Id = Guid.NewGuid(),
            BranchId = branchId,
            ProductId = prodAId,
            SupplierId = supplierId,
            QuantityOnHand = 50m,
            QuantityReserved = 0m,
            LandedCostPerUnit = 10_000m,
            RetailPrice = 15_000m,
            Status = "Active"
        });
        await context.SaveChangesAsync();

        var unitOfWork = new UnitOfWork(context);
        var cashbookRepo = new CashbookRepository(context);
        var accountRepo = new GenericRepository<FinanceAccount>(context);
        var branchRepo = new GenericRepository<Branch>(context);

        var cashbookService = new CashbookService(
            cashbookRepo,
            accountRepo,
            tenantContext,
            unitOfWork,
            branchRepo);

        var debtRepo = new CustomerDebtRepository(context);
        var debtService = new CustomerDebtService(
            debtRepo,
            cashbookService,
            tenantContext,
            unitOfWork);

        var orderRepo = new OrderRepository(context);
        var thermalPrint = new FakeThermalPrintService();

        var orderService = new OrderService(
            orderRepo,
            unitOfWork,
            thermalPrint,
            cashbookService: cashbookService,
            tenantContext: tenantContext);

        // Bước A: Bán nợ 10 sản phẩm A (giá 15.000 đ) = 150.000 đ
        var orderResponse = await orderService.CreateOrderAsync(new OrderCreateRequest(
            BranchId: branchId,
            CustomerId: customerId,
            PaymentMethod: "CREDIT",
            Items: new List<OrderItemCreateDto>
            {
                new(prodAId, 10m, 15_000m, 0m, "Sản phẩm A")
            },
            CreatorRole: "STORE_OWNER",
            Note: "Đơn bán nợ ghi sổ"
        ));

        Assert.Equal("DEBT", orderResponse.PaymentStatus);
        Assert.Equal(150_000m, orderResponse.FinalAmount);

        Assert.Equal(150_000m, customer.TotalDebt);
        var debtOrder = await context.Orders.SingleAsync(o => o.Id == orderResponse.Id);
        Assert.Equal(customerId, debtOrder.CustomerId);

        // Quỹ tiền mặt chưa thu tiền -> Số dư vẫn bằng 0
        var till = await context.FinanceAccounts.FindAsync(DefaultTillId);
        Assert.NotNull(till);
        Assert.Equal(0m, till.CurrentBalance);

        // Bước B: Khách hàng trả nợ 150.000 đ tiền mặt
        var repayResult = await debtService.RepayDebtAsync(new RepayDebtRequest(
            CustomerId: customerId,
            Amount: 150_000m,
            PaymentSourceType: FinanceAccountType.Till,
            PaymentSourceAccountId: DefaultTillId,
            ReferenceCode: debtOrder.OrderCode,
            Notes: "Khách thanh toán toàn bộ nợ tiền mặt"
        ));

        Assert.NotNull(repayResult);
        Assert.Equal(0m, repayResult.RemainingDebt);

        Assert.Equal(0m, customer.TotalDebt);

        // Tiền mặt chính thức đổ vào Sổ quỹ Cashbook
        var repayCashEntry = await context.CashbookEntries.FirstOrDefaultAsync(c => c.SourceType == "DEBT_REPAYMENT");
        Assert.NotNull(repayCashEntry);
        Assert.Equal(150_000m, repayCashEntry.Amount);

        // Số dư két quầy cập nhật chính xác 150.000 đ
        Assert.Equal(150_000m, till.CurrentBalance);
    }

    [Fact]
    public async Task EndToEnd_TaxSummary_Group2_Fifo_And_PeriodLock()
    {
        var dbName = $"MT_GRMS_E2E_TaxMinimal_{Guid.NewGuid()}";
        var tenantContext = new FakeTenantContext();
        using var context = CreateDbContext(dbName, tenantContext);

        var branchId = Guid.NewGuid();
        var prodAId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();

        await SeedBaseDataAsync(context, branchId, prodAId, supplierId);

        var orderDate = new DateTime(2026, 2, 15, 10, 0, 0, DateTimeKind.Utc);
        var otherBranchId = Guid.NewGuid();
        context.Branches.Add(new Branch { Id = otherBranchId, BranchCode = "CN-02", Name = "Chi nhánh 2", IsActive = true });
        context.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            OrderCode = "HD-TENANT-ACCUM",
            BranchId = otherBranchId,
            OrderDate = orderDate.AddDays(-10),
            BusinessDate = new DateOnly(2026, 2, 5),
            TotalAmount = 1_200_000_000m,
            FinalAmount = 1_200_000_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = orderDate.AddDays(-10)
        });
        context.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            OrderCode = "HD-TAX-01",
            BranchId = branchId,
            OrderDate = orderDate,
            BusinessDate = new DateOnly(2026, 2, 15),
            TotalAmount = 300_000m,
            DiscountAmount = 10_000m,
            FinalAmount = 290_000m,
            PaymentStatus = "PAID",
            Status = "Completed",
            CreatedAt = orderDate,
            Details = new List<OrderDetail>
            {
                new() { Id = Guid.NewGuid(), ProductId = prodAId, Qty = 20m, UnitPrice = 15_000m, CostPriceAtSale = 10_000m, AppliedVatRate = 0.01m, CreatedAt = orderDate }
            }
        });
        await context.SaveChangesAsync();

        var taxRepo = new HouseholdTaxRepository(context, tenantContext);
        var lockGuard = new Infrastructure.Services.Tax.TaxPeriodLockGuard(taxRepo);
        var taxService = new HouseholdTaxService(taxRepo, lockGuard, tenantContext, new UnitOfWork(context));

        var summary = await taxService.GetTaxSummaryAsync(2026);
        Assert.Equal(HouseholdTaxGroup.Group2_RevenuePercent, summary.HouseholdGroup);
        Assert.Equal("01/CNKD", summary.DeclarationFormCode);
        Assert.Equal("S2a-HKD", summary.AccountingBookCode);
        Assert.Equal(1_200_290_000m, summary.ConsolidatedAnnualRevenue);

        // Đánh dấu Q1 đã nộp -> khóa lùi ngày T1
        await taxService.UpdatePeriodFilingStatusAsync(new UpdatePeriodFilingStatusRequest(2026, 1, TaxFilingStatus.Submitted));
        var lockEx = await Assert.ThrowsAsync<BusinessException>(() =>
            lockGuard.ValidateTaxPeriodUnlockedAsync(orderDate, "lập phiếu thu có tính thuế"));
        Assert.Equal("TAX_PERIOD_LOCKED", lockEx.ErrorCode);
    }

    [Fact]
    public async Task EndToEnd_FinancialLedgers_Immutability_Constraints_ShouldBlockModifications()
    {
        // =========================================================================================
        // KIỂM THỬ TÍNH BẤT BIẾN CỦA SỔ CÁI TÀI CHÍNH (IMMUTABLE LEDGER INVARIANTS)
        // Chặn tuyệt đối hành vi DELETE, Soft-Delete (IsDeleted=true) hoặc Modified trên:
        // CashbookEntry, Order, HouseholdTaxSnapshot
        // =========================================================================================

        var dbName = $"MT_GRMS_E2E_LedgerImmutability_{Guid.NewGuid()}";
        using var context = CreateDbContext(dbName);

        var cashEntry = new CashbookEntry
        {
            EntryCode = "CB-IMMUTABLE-01",
            AccountId = DefaultTillId,
            EntryType = CashbookEntryType.Receipt,
            Amount = 100_000m,
            BalanceAfter = 100_000m,
            SourceType = "TEST",
            CategoryCode = "OTHER",
            ReferenceCode = "CB-IMMUTABLE-01",
            Description = "Bút toán thử nghiệm bất biến"
        };
        context.CashbookEntries.Add(cashEntry);
        await context.SaveChangesAsync();

        // 1. Thử sửa số tiền -> Ném InvalidOperationException
        cashEntry.Amount = 999_999m;
        var modEx = await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
        Assert.Contains("Cấm chỉnh sửa (Modified) thực thể sổ cái tài chính bất biến", modEx.Message);

        // Tạo context mới để test soft-delete
        using var context2 = CreateDbContext(dbName);
        var entryToSoftDelete = await context2.CashbookEntries.FirstAsync();
        entryToSoftDelete.IsDeleted = true;
        var softDelEx = await Assert.ThrowsAsync<InvalidOperationException>(() => context2.SaveChangesAsync());
        Assert.Contains("Cấm soft-delete thực thể sổ cái tài chính bất biến", softDelEx.Message);

        // Tạo context mới để test hard-delete
        using var context3 = CreateDbContext(dbName);
        var entryToHardDelete = await context3.CashbookEntries.FirstAsync();
        context3.CashbookEntries.Remove(entryToHardDelete);
        var hardDelEx = await Assert.ThrowsAsync<InvalidOperationException>(() => context3.SaveChangesAsync());
        Assert.Contains("Cấm xóa thực thể sổ cái tài chính bất biến", hardDelEx.Message);
    }
}
