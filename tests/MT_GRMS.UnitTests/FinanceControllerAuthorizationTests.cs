using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Domain.Constants;

namespace MT_GRMS.UnitTests;

public class FinanceControllerAuthorizationTests
{
    [Fact]
    public void ShiftEndpoints_RequireAuthenticatedUser()
    {
        Assert.NotNull(typeof(ShiftsController).GetCustomAttribute<AuthorizeAttribute>());
        Assert.Null(typeof(ShiftsController).GetCustomAttribute<AllowAnonymousAttribute>());
    }

    [Fact]
    public void PaymentEndpoints_RequireAuthentication_ExceptPublicQrConfig()
    {
        Assert.NotNull(typeof(PaymentsController).GetCustomAttribute<AuthorizeAttribute>());
        Assert.Null(typeof(PaymentsController).GetCustomAttribute<AllowAnonymousAttribute>());

        var publicQr = typeof(PaymentsController).GetMethod(nameof(PaymentsController.GetPublicQrConfig));
        Assert.NotNull(publicQr);
        Assert.NotNull(publicQr!.GetCustomAttribute<AllowAnonymousAttribute>());

        var checkOrder = typeof(PaymentsController).GetMethod(nameof(PaymentsController.CheckOrderStatus));
        Assert.NotNull(checkOrder);
        Assert.Null(checkOrder!.GetCustomAttribute<AllowAnonymousAttribute>());
    }

    [Fact]
    public void M7Controllers_RequireCanonicalStoreOwner()
    {
        foreach (var controller in new[]
        {
            typeof(CashbookController),
            typeof(CustomerDebtController),
            typeof(StoreOwnerDashboardController)
        })
        {
            var authorization = controller.GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(authorization);
            Assert.Equal(SystemRoles.StoreOwner, authorization!.Roles);
        }

        // FinanceAccountsController allows Staff/Employee ONLY on GetVietQrDefault; all management endpoints require StoreOwner.
        var faType = typeof(FinanceAccountsController);
        Assert.Equal(SystemRoles.HrAllStaffAndOwner, faType.GetCustomAttribute<AuthorizeAttribute>()?.Roles);
        Assert.Equal(
            SystemRoles.HrAllStaffAndOwner,
            faType.GetMethod(nameof(FinanceAccountsController.GetVietQrDefault))?.GetCustomAttribute<AuthorizeAttribute>()?.Roles);
        foreach (var ownerAction in new[]
        {
            nameof(FinanceAccountsController.GetAll),
            nameof(FinanceAccountsController.Create),
            nameof(FinanceAccountsController.EnsureBranchFunds),
            nameof(FinanceAccountsController.Update),
            nameof(FinanceAccountsController.Rename),
            nameof(FinanceAccountsController.Delete),
            nameof(FinanceAccountsController.SetStatus)
        })
        {
            var methodAuth = faType.GetMethod(ownerAction)?.GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(methodAuth);
            Assert.Equal(SystemRoles.StoreOwner, methodAuth!.Roles);
        }
    }

    [Fact]
    public void ManualCashbookCommands_RequireIdempotency()
    {
        var controller = typeof(CashbookController);

        foreach (var actionName in new[]
        {
            nameof(CashbookController.CreateReceipt),
            nameof(CashbookController.CreatePayment),
            nameof(CashbookController.TransferFunds),
            nameof(CashbookController.VoidTransaction)
        })
        {
            var action = controller.GetMethod(actionName);
            Assert.NotNull(action);
            Assert.Contains(action!.GetCustomAttributes<AuthorizeAttribute>(), attribute => attribute.Roles == SystemRoles.StoreOwner);
            Assert.NotNull(action.GetCustomAttribute<MT_GRMS.Api.Filters.RequireIdempotencyAttribute>());
        }
    }

    [Fact]
    public void HouseholdTaxAndEInvoiceControllers_RequireCanonicalStoreOwner_AndIdempotencyOnMutations()
    {
        var taxAuthAttr = typeof(HouseholdTaxController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(taxAuthAttr);
        Assert.Equal(SystemRoles.StoreOwner, taxAuthAttr!.Roles);

        var updateFilingMethod = typeof(HouseholdTaxController).GetMethod(nameof(HouseholdTaxController.UpdatePeriodFiling));
        Assert.NotNull(updateFilingMethod);
        Assert.Null(updateFilingMethod!.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.NotNull(updateFilingMethod.GetCustomAttribute<MT_GRMS.Api.Filters.RequireIdempotencyAttribute>());

        var eInvAuthAttr = typeof(EInvoiceController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(eInvAuthAttr);
        Assert.Equal(SystemRoles.StoreOwner, eInvAuthAttr!.Roles);

        var markSubmittedMethod = typeof(EInvoiceController).GetMethod(nameof(EInvoiceController.MarkSubmitted));
        Assert.NotNull(markSubmittedMethod);
        Assert.NotNull(markSubmittedMethod!.GetCustomAttribute<MT_GRMS.Api.Filters.RequireIdempotencyAttribute>());
    }

    private static string GetControllerSourcePath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "MT_GRMS.sln")))
        {
            directory = directory.Parent;
        }

        // Unit test execution may run from bin/Debug where the solution is not copied.
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "MT_GRMS.Api", "Controllers", "Finance", "PaymentsController.cs"),
            Path.Combine(Environment.CurrentDirectory, "src", "MT_GRMS.Api", "Controllers", "Finance", "PaymentsController.cs"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "MT_GRMS.Api", "Controllers", "PaymentsController.cs"),
            Path.Combine(Environment.CurrentDirectory, "src", "MT_GRMS.Api", "Controllers", "PaymentsController.cs")
        };

        return candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("Could not locate PaymentsController.cs for authorization guard test.");
    }
}
