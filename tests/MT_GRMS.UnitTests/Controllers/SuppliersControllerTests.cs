using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Suppliers;
using MT_GRMS.Application.Suppliers.Dtos;
using MT_GRMS.Domain.Enums;
using Xunit;

namespace MT_GRMS.UnitTests.Controllers;

public class SuppliersControllerTests
{
    private readonly Mock<ISupplierService> _mockSupplierService;
    private readonly SuppliersController _controller;

    public SuppliersControllerTests()
    {
        _mockSupplierService = new Mock<ISupplierService>();
        _controller = new SuppliersController(_mockSupplierService.Object);
    }

    [Fact]
    public async Task GetSuppliers_ReturnsOkWithPagedResult()
    {
        var filter = new SupplierQueryFilter();
        var paged = new PagedResult<SupplierSummaryDto>
        {
            Items = new List<SupplierSummaryDto>
            {
                new() { Id = Guid.NewGuid(), Code = "SUP-01", Name = "Supplier 1" }
            },
            TotalItems = 1,
            Page = 1,
            PageSize = 20
        };
        _mockSupplierService.Setup(s => s.GetSuppliersAsync(filter, It.IsAny<CancellationToken>()))
            .ReturnsAsync(paged);

        var result = await _controller.GetSuppliers(filter, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<PagedResult<SupplierSummaryDto>>>(ok.Value);
        Assert.True(resp.Success);
        Assert.Single(resp.Data!.Items);
        Assert.Equal("SUP-01", resp.Data.Items[0].Code);
    }

    [Fact]
    public async Task GetSearchSuggestions_ReturnsOkWithSuggestions()
    {
        var expected = new SupplierSearchSuggestionsDto();
        _mockSupplierService.Setup(s => s.GetSearchSuggestionsAsync("test", 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var result = await _controller.GetSearchSuggestions("test", 10, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<SupplierSearchSuggestionsDto>>(ok.Value);
        Assert.True(resp.Success);
        Assert.Same(expected, resp.Data);
    }

    [Fact]
    public async Task GetById_WhenSupplierExists_ReturnsOk()
    {
        var id = Guid.NewGuid();
        var detail = new SupplierDetailDto { Id = id, Code = "SUP-01", Name = "Supplier 1" };
        _mockSupplierService.Setup(s => s.GetByIdAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(detail);

        var result = await _controller.GetById(id, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<SupplierDetailDto>>(ok.Value);
        Assert.True(resp.Success);
        Assert.Equal(id, resp.Data!.Id);
    }

    [Fact]
    public async Task GetById_WhenSupplierNotFound_ReturnsNotFound()
    {
        var id = Guid.NewGuid();
        _mockSupplierService.Setup(s => s.GetByIdAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((SupplierDetailDto?)null);

        var result = await _controller.GetById(id, CancellationToken.None);

        var notFound = Assert.IsType<NotFoundObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<object>>(notFound.Value);
        Assert.False(resp.Success);
        Assert.Equal("NOT_FOUND", resp.ErrorCode);
    }

    [Fact]
    public async Task Create_ReturnsCreatedAtAction()
    {
        var command = new CreateSupplierCommand { Name = "New Supplier", Code = "SUP-NEW" };
        var created = new SupplierDetailDto { Id = Guid.NewGuid(), Name = "New Supplier", Code = "SUP-NEW" };
        _mockSupplierService.Setup(s => s.CreateSupplierAsync(command, It.IsAny<CancellationToken>()))
            .ReturnsAsync(created);

        var result = await _controller.Create(command, CancellationToken.None);

        var createdResult = Assert.IsType<CreatedAtActionResult>(result);
        Assert.Equal(nameof(SuppliersController.GetById), createdResult.ActionName);
        Assert.Equal(created.Id, createdResult.RouteValues!["id"]);
    }

    [Fact]
    public async Task Update_ReturnsOk()
    {
        var id = Guid.NewGuid();
        var command = new UpdateSupplierCommand { Name = "Updated Supplier" };
        var updated = new SupplierDetailDto { Id = id, Name = "Updated Supplier" };
        _mockSupplierService.Setup(s => s.UpdateSupplierAsync(id, command, It.IsAny<CancellationToken>()))
            .ReturnsAsync(updated);

        var result = await _controller.Update(id, command, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<SupplierDetailDto>>(ok.Value);
        Assert.True(resp.Success);
        Assert.Equal("Updated Supplier", resp.Data!.Name);
    }

    [Fact]
    public async Task UpdateBasic_ReturnsOk()
    {
        var id = Guid.NewGuid();
        var command = new UpdateBasicSupplierCommand { Name = "Updated Basic" };
        var updated = new SupplierDetailDto { Id = id, Name = "Updated Basic" };
        _mockSupplierService.Setup(s => s.UpdateBasicSupplierAsync(id, command, It.IsAny<CancellationToken>()))
            .ReturnsAsync(updated);

        var result = await _controller.UpdateBasic(id, command, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<SupplierDetailDto>>(ok.Value);
        Assert.True(resp.Success);
        Assert.Equal("Updated Basic", resp.Data!.Name);
    }

    [Fact]
    public async Task UpdateBank_ReturnsOk()
    {
        var id = Guid.NewGuid();
        var command = new UpdateSupplierBankCommand { BankAccountNumber = "123456789" };
        var updated = new SupplierDetailDto { Id = id, BankAccountNumber = "123456789" };
        _mockSupplierService.Setup(s => s.UpdateBankAsync(id, command, It.IsAny<CancellationToken>()))
            .ReturnsAsync(updated);

        var result = await _controller.UpdateBank(id, command, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<SupplierDetailDto>>(ok.Value);
        Assert.True(resp.Success);
        Assert.Equal("123456789", resp.Data!.BankAccountNumber);
    }

    [Fact]
    public async Task UpdateVat_ReturnsOk()
    {
        var id = Guid.NewGuid();
        var command = new UpdateSupplierVatCommand { CompanyName = "VAT Company" };
        var updated = new SupplierDetailDto { Id = id, CompanyName = "VAT Company" };
        _mockSupplierService.Setup(s => s.UpdateVatAsync(id, command, It.IsAny<CancellationToken>()))
            .ReturnsAsync(updated);

        var result = await _controller.UpdateVat(id, command, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<SupplierDetailDto>>(ok.Value);
        Assert.True(resp.Success);
        Assert.Equal("VAT Company", resp.Data!.CompanyName);
    }

    [Fact]
    public async Task UpdateStatus_ReturnsOk()
    {
        var id = Guid.NewGuid();
        var request = new UpdateSupplierStatusRequest { Status = SupplierStatus.Active };
        var updated = new SupplierDetailDto { Id = id, Status = SupplierStatus.Active };
        _mockSupplierService.Setup(s => s.UpdateStatusAsync(id, request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(updated);

        var result = await _controller.UpdateStatus(id, request, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<SupplierDetailDto>>(ok.Value);
        Assert.True(resp.Success);
        Assert.Equal(SupplierStatus.Active, resp.Data!.Status);
    }

    [Fact]
    public async Task Delete_ReturnsOk()
    {
        var id = Guid.NewGuid();
        _mockSupplierService.Setup(s => s.DeleteSupplierAsync(id, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var result = await _controller.Delete(id, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<bool>>(ok.Value);
        Assert.True(resp.Success);
        Assert.True(resp.Data);
    }

    [Fact]
    public async Task GetApSummary_ReturnsOk()
    {
        var id = Guid.NewGuid();
        var summary = new SupplierApSummaryDto { SupplierId = id, CurrentDebt = 1000m };
        _mockSupplierService.Setup(s => s.GetApSummaryAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(summary);

        var result = await _controller.GetApSummary(id, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<SupplierApSummaryDto>>(ok.Value);
        Assert.True(resp.Success);
        Assert.Equal(1000m, resp.Data!.CurrentDebt);
    }

    [Fact]
    public async Task GetTransactions_ReturnsOk()
    {
        var id = Guid.NewGuid();
        var paged = new PagedResult<SupplierTransactionDto>
        {
            Items = new List<SupplierTransactionDto>(),
            TotalItems = 0,
            Page = 1,
            PageSize = 20
        };
        _mockSupplierService.Setup(s => s.GetTransactionsAsync(id, 1, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(paged);

        var result = await _controller.GetTransactions(id, 1, 20, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<PagedResult<SupplierTransactionDto>>>(ok.Value);
        Assert.True(resp.Success);
    }

    [Fact]
    public async Task GetAPLedger_ReturnsOk()
    {
        var id = Guid.NewGuid();
        var paged = new PagedResult<SupplierAPLedgerDto>
        {
            Items = new List<SupplierAPLedgerDto>(),
            TotalItems = 0,
            Page = 1,
            PageSize = 20
        };
        _mockSupplierService.Setup(s => s.GetAPLedgerAsync(id, null, null, 1, 20, It.IsAny<CancellationToken>(), null))
            .ReturnsAsync(paged);

        var result = await _controller.GetAPLedger(id, null, null, null, 1, 20, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<PagedResult<SupplierAPLedgerDto>>>(ok.Value);
        Assert.True(resp.Success);
    }

    [Fact]
    public async Task RecordAPTransaction_SetsSupplierIdAndReturnsCreatedAtAction()
    {
        var id = Guid.NewGuid();
        var command = new RecordAPTransactionCommand { Amount = 500m };
        var ledgerDto = new SupplierAPLedgerDto { Id = Guid.NewGuid(), SupplierId = id, Amount = 500m };
        _mockSupplierService.Setup(s => s.RecordAPTransactionAsync(command, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ledgerDto);

        var result = await _controller.RecordAPTransaction(id, command, CancellationToken.None);

        Assert.Equal(id, command.SupplierId);
        var created = Assert.IsType<CreatedAtActionResult>(result);
        Assert.Equal(nameof(SuppliersController.GetAPLedger), created.ActionName);
        Assert.Equal(id, created.RouteValues!["id"]);
    }

    [Fact]
    public async Task LinkCustomer_ReturnsOk()
    {
        var id = Guid.NewGuid();
        var request = new LinkCustomerRequest { CustomerId = Guid.NewGuid() };
        var detail = new SupplierDetailDto { Id = id };
        _mockSupplierService.Setup(s => s.LinkCustomerAsync(id, request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(detail);

        var result = await _controller.LinkCustomer(id, request, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var resp = Assert.IsType<ApiResponse<SupplierDetailDto>>(ok.Value);
        Assert.True(resp.Success);
    }
}
