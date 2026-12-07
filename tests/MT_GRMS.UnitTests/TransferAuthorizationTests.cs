using Moq;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Transfers;
using MT_GRMS.Domain.Entities.Inventory;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.UnitTests;

public class TransferAuthorizationTests
{
    [Fact]
    public async Task SaaSAdmin_CannotEnterTransferServiceEvenWithForgedTenantAndBranchContext()
    {
        var branchId = Guid.NewGuid();
        var transfer = new Transfer
        {
            TenantId = "tenant-1",
            FromBranchId = branchId,
            ToBranchId = Guid.NewGuid(),
            Status = TransferStatus.Pending
        };
        var transferRepo = new Mock<ITransferRepository>();
        transferRepo.Setup(x => x.GetTransferForUpdateAsync("tenant-1", transfer.Id, It.IsAny<CancellationToken>())).ReturnsAsync(transfer);
        var service = CreateService(transferRepo.Object, new TestTenantContext("ADMIN", branchId));

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CancelTransferAsync(transfer.Id, new CancelTransferRequest("test"), CancellationToken.None));

        Assert.Equal("FORBIDDEN", ex.ErrorCode);
        transferRepo.Verify(x => x.GetTransferForUpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("BRANCH_MANAGER")]
    [InlineData("OWNER")]
    [InlineData("ADMIN")]
    public async Task UnknownOrAdminRoles_CannotListTransfers(string role)
    {
        var transferRepo = new Mock<ITransferRepository>();
        var service = CreateService(transferRepo.Object, new TestTenantContext(role, Guid.NewGuid()));

        var ex = await Assert.ThrowsAsync<BusinessException>(() => service.GetTransfersAsync(
            new TransferFilterParams(null, null, null, null, null, null), CancellationToken.None));

        Assert.Equal("FORBIDDEN", ex.ErrorCode);
        transferRepo.Verify(x => x.GetPagedAsync(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<TransferFilterParams>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("STAFF")]
    [InlineData("EMPLOYEE")]
    public async Task StaffAndEmployeeRoles_CanListOwnBranchTransfers(string role)
    {
        var branchId = Guid.NewGuid();
        var transferRepo = new Mock<ITransferRepository>();
        transferRepo.Setup(x => x.GetPagedAsync("tenant-1", branchId, It.IsAny<TransferFilterParams>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<Transfer>(), 0));
        var service = CreateService(transferRepo.Object, new TestTenantContext(role, branchId));

        var result = await service.GetTransfersAsync(new TransferFilterParams(null, null, null, null, null, null), CancellationToken.None);

        Assert.Empty(result.Items);
        transferRepo.Verify(x => x.GetPagedAsync("tenant-1", branchId, It.IsAny<TransferFilterParams>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("STAFF")]
    [InlineData("EMPLOYEE")]
    public async Task StaffAndEmployee_CannotCreateTransfer(string role)
    {
        var branchId = Guid.NewGuid();
        var service = CreateService(Mock.Of<ITransferRepository>(), new TestTenantContext(role, branchId));
        var request = new CreateTransferRequest(
            branchId,
            Guid.NewGuid(),
            null,
            [new TransferLineRequest(Guid.NewGuid(), 1m)]);

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.CreateTransferAsync(request, CancellationToken.None));

        Assert.Equal("FORBIDDEN", ex.ErrorCode);
    }

    [Fact]
    public async Task UnassignedStaff_IsRejectedWithForbidden()
    {
        var service = CreateService(Mock.Of<ITransferRepository>(), new TestTenantContext("STAFF", null));

        var ex = await Assert.ThrowsAsync<BusinessException>(() =>
            service.GetTransfersAsync(new TransferFilterParams(null, null, null, null, null, null), CancellationToken.None));

        Assert.Equal("FORBIDDEN", ex.ErrorCode);
    }

    private static TransferService CreateService(
        ITransferRepository transferRepository,
        ITenantContext tenant,
        IUnitOfWork? unitOfWork = null)
        => new(
            Mock.Of<IRepository<Transfer>>(),
            Mock.Of<IRepository<TransferDetail>>(),
            Mock.Of<IRepository<BranchStock>>(),
            Mock.Of<IRepository<Branch>>(),
            transferRepository,
            tenant,
            unitOfWork ?? Mock.Of<IUnitOfWork>());

    private sealed class TestTenantContext(string role, Guid? branchId) : ITenantContext
    {
        public string CurrentTenantId => "tenant-1";
        public Guid CurrentUserId => Guid.NewGuid();
        public Guid? CurrentBranchId => branchId;
        public string CurrentRole => role;
        public void SetContext(string tenantId, Guid userId, Guid? currentBranchId) { }
        public void SetRole(string? currentRole) { }
    }
}
