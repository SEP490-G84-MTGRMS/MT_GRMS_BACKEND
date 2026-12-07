using Microsoft.AspNetCore.Mvc;
using Moq;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Debt;
using MT_GRMS.Application.Debt.Dtos;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.UnitTests.Controllers;

public class CustomerDebtControllerTests
{
    private readonly Mock<ICustomerDebtService> _mockDebtService = new(MockBehavior.Strict);
    private readonly CustomerDebtController _controller;

    public CustomerDebtControllerTests()
    {
        _controller = new CustomerDebtController(_mockDebtService.Object);
    }

    [Theory]
    [InlineData(100_000)]
    [InlineData(0)]
    public async Task RepayDebt_ReturnsLedgerEntryAndRemainingBalance(int remainingDebt)
    {
        using var cancellation = new CancellationTokenSource();
        var request = new RepayDebtRequest(Guid.NewGuid(), 200_000m, Guid.NewGuid(), "REC-01", null);
        var cashbookEntryId = Guid.NewGuid();
        var receipt = new RepaymentResultResponse(cashbookEntryId, "DE-01", request.Amount,
            request.Amount + remainingDebt, remainingDebt);
        _mockDebtService.Setup(service => service.RepayDebtAsync(request, cancellation.Token)).ReturnsAsync(receipt);

        var action = await _controller.RepayDebt(request, cancellation.Token);

        var response = Assert.IsType<ApiResponse<RepaymentResultResponse>>(Assert.IsType<OkObjectResult>(action.Result).Value);
        Assert.True(response.Success);
        Assert.Equal(receipt, response.Data);
    }

    [Theory]
    [InlineData("INVALID_AMOUNT")]
    [InlineData("REPAYMENT_EXCEEDS_DEBT")]
    [InlineData("TILL_DEBT_REPAYMENT_DENIED")]
    [InlineData("SEPAY_BANK_MANUAL_REPAYMENT_BLOCKED")]
    public async Task RepayDebt_PropagatesBusinessFailure(string errorCode)
    {
        var request = new RepayDebtRequest(Guid.NewGuid(), 200_000m, Guid.NewGuid(), null, null);
        var failure = new BusinessException(errorCode, "Thu nợ không hợp lệ.");
        _mockDebtService.Setup(service => service.RepayDebtAsync(request, CancellationToken.None)).ThrowsAsync(failure);

        var exception = await Assert.ThrowsAsync<BusinessException>(() => _controller.RepayDebt(request, CancellationToken.None));

        Assert.Equal(errorCode, exception.ErrorCode);
    }
}
