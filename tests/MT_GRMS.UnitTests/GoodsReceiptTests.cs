using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.GoodsReceipts;
using MT_GRMS.Application.GoodsReceipts.Dtos;
using MT_GRMS.Domain.Entities.Catalog;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.Supplier;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests;

public class GoodsReceiptTests
{
    private readonly FakeGoodsReceiptRepository _repo;
    private readonly FakeTenantContext _tenantContext;
    private readonly GoodsReceiptService _service;

    private readonly Guid _branchId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly Guid _supplierId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly Guid _milkProdId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private readonly Guid _milkCartonUnitId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private readonly Guid _waterProdId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    public GoodsReceiptTests()
    {
        _repo = new FakeGoodsReceiptRepository();
        _tenantContext = new FakeTenantContext("tenant-test-1");
        _service = new GoodsReceiptService(_repo, _tenantContext);

        _repo.Suppliers.Add(new Supplier
        {
            Id = _supplierId,
            TenantId = "tenant-test-1",
            Code = "SUP-01",
            Name = "Công ty Tươi Sạch",
            Status = SupplierStatus.Active,


        });

        _repo.Branches.Add(new Branch
        {
            Id = _branchId,
            TenantId = "tenant-test-1",
            BranchCode = "BR-01",
            Name = "Chi nhánh Chính",
            IsActive = true
        });

        _repo.Products.Add(new Product
        {
            Id = _milkProdId,
            TenantId = "tenant-test-1",
            ProductCode = "SP-MILK",
            Name = "Sữa Tươi Vinamilk 1L",
            BaseUnit = "Hộp",
            CostPrice = 20000m,
            SellingPrice = 32000m,
            HasBatches = true,
            Status = ProductStatus.Active,
            Units = new List<ProductUnit>
            {
                new() { Id = Guid.NewGuid(), ProductId = _milkProdId, UnitName = "Hộp", ConversionRate = 1m, IsBaseUnit = true },
                new() { Id = _milkCartonUnitId, ProductId = _milkProdId, UnitName = "Thùng", ConversionRate = 12m, IsPurchaseUnit = true }
            }
        });

        _repo.Products.Add(new Product
        {
            Id = _waterProdId,
            TenantId = "tenant-test-1",
            ProductCode = "SP-WATER",
            Name = "Nước suối Aquafina",
            BaseUnit = "Chai",
            CostPrice = 3500m,
            SellingPrice = 6000m,
            HasBatches = false,
            Status = ProductStatus.Active
        });
    }

    [Fact]
    public async Task CreateAndComplete_ConvertsPurchaseUnitToBaseStock_UpdatesCostAndActiveBranchProduct()
    {
        // Nhập 2 Thùng sữa (ConversionRate = 12) giá 240,000đ/thùng -> 24 Hộp giá vốn 20,000đ/hộp
        var draft = await _service.CreateGoodsReceiptAsync(new CreateGoodsReceiptCommand
        {
            SupplierId = _supplierId,
            BranchId = _branchId,
            InvoiceNo = "HD-001",
            PaymentMethod = "AP",
            AutoComplete = false,
            Lines = new List<CreateGoodsReceiptLineCommand>
            {
                new()
                {
                    ProductId = _milkProdId,
                    UnitId = _milkCartonUnitId,
                    DeliveredQty = 2m,
                    AcceptedQty = 2m,
                    UnitPrice = 240000m,
                    BatchCode = "LOT-MILK-01",
                    ExpiryDate = DateTime.UtcNow.AddDays(45) // ManufactureDate omitted intentionally
                }
            }
        });

        Assert.Equal("DRAFT", draft.Status);
        Assert.Empty(_repo.BranchStocks);

        var completed = await _service.CompleteGoodsReceiptAsync(draft.Id, new CompleteGoodsReceiptCommand { Note = "Đã kiểm đủ" });
        Assert.Equal("COMPLETED", completed.Status);
        Assert.Equal(480000m, completed.GrandTotal);

        var stock = Assert.Single(_repo.BranchStocks);
        Assert.Equal(24m, stock.QuantityOnHand);
        Assert.Equal(20000m, stock.LandedCostPerUnit);
        Assert.Equal("LOT-MILK-01", stock.BatchCode);
        Assert.Null(stock.ManufactureDate);
        Assert.Contains(_repo.EnsuredBranchProducts, x => x.BranchId == _branchId && x.ProductId == _milkProdId);

        // AP payment records 1 PurchaseInvoice ledger entry
        var ledger = Assert.Single(_repo.Ledgers);
        Assert.Equal(APDocType.PurchaseInvoice, ledger.DocType);
        Assert.Equal(480000m, ledger.Amount);
        Assert.Equal(480000m, ledger.BalanceAfter);
    }

    [Fact]
    public async Task CreateWithAutoCompleteAndMultipleBatches_ExpandsLinesAndPaysCashImmediately()
    {
        var completed = await _service.CreateGoodsReceiptAsync(new CreateGoodsReceiptCommand
        {
            SupplierId = _supplierId,
            BranchId = _branchId,
            PaymentMethod = "CASH",
            AutoComplete = true,
            Lines = new List<CreateGoodsReceiptLineCommand>
            {
                new()
                {
                    ProductId = _milkProdId,
                    UnitName = "Hộp",
                    ConversionRate = 1m,
                    UnitPrice = 21000m,
                    Batches = new List<GoodsReceiptBatchLineDto>
                    {
                        new() { BatchCode = "B1", AcceptedQty = 10m, ExpiryDate = DateTime.UtcNow.AddDays(20) },
                        new() { BatchCode = "B2", AcceptedQty = 15m, ExpiryDate = DateTime.UtcNow.AddDays(60) }
                    }
                }
            }
        });

        Assert.Equal("COMPLETED", completed.Status);
        Assert.Equal(2, completed.Lines.Count);
        Assert.Equal(2, _repo.BranchStocks.Count);
        Assert.Equal(10m, _repo.BranchStocks.Single(s => s.BatchCode == "B1").QuantityOnHand);
        Assert.Equal(15m, _repo.BranchStocks.Single(s => s.BatchCode == "B2").QuantityOnHand);
        Assert.Equal(21000m, _repo.Products.Single(p => p.Id == _milkProdId).CostPrice);

        // CASH payment creates PurchaseInvoice + PaymentVoucher
        Assert.Equal(2, _repo.Ledgers.Count);
        Assert.Contains(_repo.Ledgers, l => l.DocType == APDocType.PurchaseInvoice && l.Amount == 525000m);
        Assert.Contains(_repo.Ledgers, l => l.DocType == APDocType.PaymentVoucher && l.BalanceAfter == 0m);
    }

    [Fact]
    public async Task ValidationAndCancellationRules_ShouldThrowBusinessExceptions()
    {
        await Assert.ThrowsAsync<BusinessException>(() =>
            _service.CreateGoodsReceiptAsync(new CreateGoodsReceiptCommand { SupplierId = Guid.Empty, BranchId = _branchId }));

        await Assert.ThrowsAsync<BusinessException>(() =>
            _service.CreateGoodsReceiptAsync(new CreateGoodsReceiptCommand { SupplierId = _supplierId, BranchId = Guid.Empty }));

        var draftMissingExpiry = await _service.CreateGoodsReceiptAsync(new CreateGoodsReceiptCommand
        {
            SupplierId = _supplierId,
            BranchId = _branchId,
            AutoComplete = false,
            Lines = new List<CreateGoodsReceiptLineCommand>
            {
                new()
                {
                    ProductId = _milkProdId,
                    DeliveredQty = 5m,
                    AcceptedQty = 5m,
                    UnitPrice = 20000m,
                    BatchCode = "LOT-NO-EXP",
                    ExpiryDate = null
                }
            }
        });

        var exExpiry = await Assert.ThrowsAsync<BusinessException>(() =>
            _service.CompleteGoodsReceiptAsync(draftMissingExpiry.Id, new CompleteGoodsReceiptCommand()));
        Assert.Equal("EXPIRY_DATE_REQUIRED", exExpiry.ErrorCode);

        await Assert.ThrowsAsync<BusinessException>(() =>
            _service.CancelGoodsReceiptAsync(draftMissingExpiry.Id, new CancelGoodsReceiptCommand { Reason = " " }));

        var cancelled = await _service.CancelGoodsReceiptAsync(draftMissingExpiry.Id, new CancelGoodsReceiptCommand { Reason = "Sai chứng từ" });
        Assert.Equal("CANCELLED", cancelled.Status);
    }

    [Fact]
    public async Task NonBatchProduct_ClearsBatchFieldsAndAddsNonBatchStock()
    {
        var completed = await _service.CreateGoodsReceiptAsync(new CreateGoodsReceiptCommand
        {
            SupplierId = _supplierId,
            BranchId = _branchId,
            AutoComplete = true,
            Lines = new List<CreateGoodsReceiptLineCommand>
            {
                new()
                {
                    ProductId = _waterProdId,
                    DeliveredQty = 20m,
                    AcceptedQty = 20m,
                    UnitPrice = 3600m
                }
            }
        });

        Assert.Equal("COMPLETED", completed.Status);
        var stock = Assert.Single(_repo.BranchStocks);
        Assert.Null(stock.BatchCode);
        Assert.Equal(20m, stock.QuantityOnHand);
        Assert.Equal(3600m, _repo.Products.Single(p => p.Id == _waterProdId).CostPrice);
    }

    private sealed class FakeGoodsReceiptRepository : IGoodsReceiptRepository
    {
        public List<GoodsReceipt> Receipts { get; } = new();
        public List<Supplier> Suppliers { get; } = new();
        public List<Branch> Branches { get; } = new();
        public List<Product> Products { get; } = new();
        public List<BranchStock> BranchStocks { get; } = new();
        public List<SupplierDebtHistory> Ledgers { get; } = new();
        public List<(Guid BranchId, Guid ProductId)> EnsuredBranchProducts { get; } = new();

        public Task<decimal> GetSupplierDebtAsync(string tenantId, Guid supplierId, CancellationToken cancellationToken = default)
            => Task.FromResult(Ledgers.Where(l => l.SupplierId == supplierId && l.TenantId == tenantId && !l.IsDeleted).Sum(l => l.Amount * l.Direction));

        public Task<PagedResult<GoodsReceiptDto>> GetPagedAsync(string tenantId, GoodsReceiptFilterQuery query, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new PagedResult<GoodsReceiptDto> { Items = new List<GoodsReceiptDto>(), Page = 1, PageSize = 20, TotalItems = 0 });
        }

        public Task<GoodsReceipt?> GetByIdAsync(string tenantId, Guid id, CancellationToken cancellationToken = default)
        {
            var r = Receipts.FirstOrDefault(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted);
            if (r != null)
            {
                r.Supplier ??= Suppliers.FirstOrDefault(s => s.Id == r.SupplierId);
                r.Branch ??= Branches.FirstOrDefault(b => b.Id == r.BranchId);
                foreach (var l in r.Lines)
                {
                    l.Product ??= Products.FirstOrDefault(p => p.Id == l.ProductId);
                }
            }
            return Task.FromResult(r);
        }

        public Task<GoodsReceipt> AddAsync(GoodsReceipt goodsReceipt, CancellationToken cancellationToken = default)
        {
            Receipts.Add(goodsReceipt);
            return Task.FromResult(goodsReceipt);
        }

        public Task UpdateAsync(GoodsReceipt goodsReceipt, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<string> GenerateCodeAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult($"GRN-TEST-{Receipts.Count + 1:D3}");
        }

        public Task<Branch?> GetBranchByIdAsync(string tenantId, Guid branchId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Branches.FirstOrDefault(b => b.Id == branchId && !b.IsDeleted));
        }

        public Task<BranchStock?> GetBranchStockAsync(string tenantId, Guid branchId, Guid productId, string? batchCode, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(BranchStocks.FirstOrDefault(s =>
                s.BranchId == branchId && s.ProductId == productId && s.BatchCode == batchCode && !s.IsDeleted));
        }

        public Task AddBranchStockAsync(BranchStock stock, CancellationToken cancellationToken = default)
        {
            BranchStocks.Add(stock);
            return Task.CompletedTask;
        }

        public Task EnsureActiveBranchProductAsync(string tenantId, Guid branchId, Product product, CancellationToken cancellationToken = default)
        {
            EnsuredBranchProducts.Add((branchId, product.Id));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyDictionary<Guid, Product>> GetProductsByIdsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
        {
            var idSet = productIds.ToHashSet();
            IReadOnlyDictionary<Guid, Product> map = Products.Where(p => idSet.Contains(p.Id)).ToDictionary(p => p.Id);
            return Task.FromResult(map);
        }

        public Task<Product?> GetProductByIdAsync(string tenantId, Guid productId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Products.FirstOrDefault(p => p.Id == productId));
        }

        public Task<decimal> GetTotalProductStockAsync(string tenantId, Guid productId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(BranchStocks.Where(s => s.ProductId == productId).Sum(s => s.QuantityOnHand));
        }

        public Task<Supplier?> GetSupplierByIdAsync(string tenantId, Guid supplierId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Suppliers.FirstOrDefault(s => s.Id == supplierId && !s.IsDeleted));
        }

        public Task AddSupplierLedgerAsync(SupplierDebtHistory ledger, CancellationToken cancellationToken = default)
        {
            Ledgers.Add(ledger);
            return Task.CompletedTask;
        }

        public Task<bool> UserExistsAsync(string userId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(true);
        }
    }

    private sealed class FakeTenantContext : ITenantContext
    {
        public string CurrentTenantId { get; set; }
        public Guid CurrentUserId { get; set; } = Guid.Parse("11111111-1111-1111-1111-111111111111");
        public Guid? CurrentBranchId { get; set; }
        public string CurrentRole { get; set; } = "STORE_OWNER";

        public FakeTenantContext(string tenantId) => CurrentTenantId = tenantId;

        public void SetContext(string tenantId, Guid userId, Guid? branchId)
        {
            CurrentTenantId = tenantId;
            CurrentUserId = userId;
            CurrentBranchId = branchId;
        }

        public void SetRole(string? role) => CurrentRole = role ?? string.Empty;
    }
}
