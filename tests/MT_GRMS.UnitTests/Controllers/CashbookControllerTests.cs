using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.Cashbook;
using MT_GRMS.Application.Cashbook.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.Finance;
using MT_GRMS.Domain.Enums;
using Xunit;

namespace MT_GRMS.UnitTests.Controllers;

public class CashbookControllerTests
{
    private readonly Mock<ICashbookService> _mockCashbookService;
    private readonly CashbookController _controller;

    public CashbookControllerTests()
    {
        _mockCashbookService = new Mock<ICashbookService>();
        _controller = new CashbookController(_mockCashbookService.Object);
    }

    [Fact]
    public async Task GetEntries_ShouldReturnOk_WithEntries()
    {
        var entries = new List<CashbookEntryResponse>
        {
            new(
                Guid.NewGuid(),
                "CB-001",
                Guid.NewGuid(),
                "Safe",
                Guid.NewGuid(),
                "Receipt",
                100_000m,
                100_000m,
                "ORDER",
                Guid.NewGuid(),
                "ORD-001",
                "Ban hang",
                DateTime.UtcNow)
        };

        _mockCashbookService
            .Setup(s => s.GetEntriesPageAsync(It.Is<CashbookEntryQuery>(q => q.Page == 1 && q.PageSize == 50), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedResult<CashbookEntryResponse> { Items = entries, TotalItems = 51 });

        var actionResult = await _controller.GetEntries(new CashbookEntryQuery(), CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(actionResult.Result);
        var apiResponse = Assert.IsType<CashbookEntriesResponse>(okResult.Value);
        Assert.Equal(51, apiResponse.TotalItems);
        Assert.True(apiResponse.Success);
        Assert.Single(apiResponse.Data!);
    }

    [Fact]
    public async Task GetAccounts_ShouldReturnOk()
    {
        var accounts = new List<CashAccountResponse>
        {
            new(Guid.NewGuid(), Guid.NewGuid(), "Branch 1", "Till 1", "Till", null, null, 1_000_000m, true, false)
        };

        _mockCashbookService
            .Setup(s => s.GetAccountsAsync(null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(accounts);

        var actionResult = await _controller.GetAccounts(null, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(actionResult.Result);
        var apiResponse = Assert.IsType<ApiResponse<List<CashAccountResponse>>>(okResult.Value);
        Assert.True(apiResponse.Success);
        Assert.Single(apiResponse.Data!);
    }

    [Fact]
    public async Task CreateReceipt_ShouldReturnOk()
    {
        var request = new CreateReceiptRequest(Guid.NewGuid(), 200_000m, "MANUAL", "Thu tien khach", "REF-1");
        var response = new CashbookEntryResponse(
            Guid.NewGuid(),
            "CB-002",
            request.AccountId,
            "Safe",
            null,
            "Receipt",
            200_000m,
            1_200_000m,
            "MANUAL",
            null,
            "REF-1",
            request.Description ?? "",
            DateTime.UtcNow);

        _mockCashbookService
            .Setup(s => s.CreateReceiptAsync(request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);

        var actionResult = await _controller.CreateReceipt(request, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(actionResult.Result);
        var apiResponse = Assert.IsType<ApiResponse<CashbookEntryResponse>>(okResult.Value);
        Assert.True(apiResponse.Success);
        Assert.Equal("CB-002", apiResponse.Data?.EntryCode);
    }

    [Fact]
    public async Task CreatePayment_ShouldReturnOk()
    {
        var request = new CreatePaymentRequest(Guid.NewGuid(), 50_000m, "EXPENSE", "Mua nuoc", "EXP-1");
        var response = new CashbookEntryResponse(
            Guid.NewGuid(),
            "CB-003",
            request.AccountId,
            "Safe",
            null,
            "Payment",
            50_000m,
            950_000m,
            "EXPENSE",
            null,
            "EXP-1",
            request.Description ?? "",
            DateTime.UtcNow);

        _mockCashbookService
            .Setup(s => s.CreatePaymentAsync(request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);

        var actionResult = await _controller.CreatePayment(request, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(actionResult.Result);
        var apiResponse = Assert.IsType<ApiResponse<CashbookEntryResponse>>(okResult.Value);
        Assert.True(apiResponse.Success);
        Assert.Equal("CB-003", apiResponse.Data?.EntryCode);
    }

    [Fact]
    public async Task TransferFunds_ShouldReturnOk()
    {
        var request = new TransferFundRequest(Guid.NewGuid(), Guid.NewGuid(), 1_000_000m, "Chuyen tien");
        var payment = new CashbookEntryResponse(Guid.NewGuid(), "CB-OUT", request.FromAccountId, "Safe", null, "Payment", 1_000_000m, 0m, "TRANSFER", null, "REF", "Note", DateTime.UtcNow);
        var receipt = new CashbookEntryResponse(Guid.NewGuid(), "CB-IN", request.ToAccountId, "Bank", null, "Receipt", 1_000_000m, 1_000_000m, "TRANSFER", null, "REF", "Note", DateTime.UtcNow);
        var response = new TransferFundResponse(payment, receipt);

        _mockCashbookService
            .Setup(s => s.TransferFundsAsync(request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);

        var actionResult = await _controller.TransferFunds(request, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(actionResult.Result);
        var apiResponse = Assert.IsType<ApiResponse<TransferFundResponse>>(okResult.Value);
        Assert.True(apiResponse.Success);
        Assert.Equal("CB-OUT", apiResponse.Data?.Payment.EntryCode);
    }

    [Fact]
    public async Task VoidTransaction_ShouldReturnOk()
    {
        var entryId = Guid.NewGuid();
        var request = new VoidEntryRequest("Ghi nham");
        var response = new CashbookEntryResponse(
            Guid.NewGuid(),
            "CB-VOID",
            Guid.NewGuid(),
            "Safe",
            null,
            "Payment",
            100_000m,
            900_000m,
            "VOID",
            entryId,
            entryId.ToString(),
            "Huy giao dich",
            DateTime.UtcNow);

        _mockCashbookService
            .Setup(s => s.VoidTransactionAsync(entryId, request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);

        var actionResult = await _controller.VoidTransaction(entryId, request, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(actionResult.Result);
        var apiResponse = Assert.IsType<ApiResponse<CashbookEntryResponse>>(okResult.Value);
        Assert.True(apiResponse.Success);
        Assert.Equal("CB-VOID", apiResponse.Data?.EntryCode);
    }
}
