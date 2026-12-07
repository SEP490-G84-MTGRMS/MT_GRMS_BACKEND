using MT_GRMS.Application.Debt.Dtos;
using MT_GRMS.Domain.Entities.Sales;
using Riok.Mapperly.Abstractions;

namespace MT_GRMS.Application.Debt;

/// <summary>
/// Mapper compile-time (Riok.Mapperly) chuyển đổi thực thể Customer sang CustomerResponse.
/// </summary>
[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Target)]
internal static partial class CustomerDebtMapper
{
    public static CustomerResponse ToCustomerResponse(
        Customer customer,
        bool includeDebt = true,
        List<CustomerInvoiceSummaryResponse>? invoices = null,
        List<CustomerPaymentSummaryResponse>? payments = null,
        int debtOrderCount = 0,
        decimal totalDebtPurchased = 0m)
    {
        return MapCustomerCore(
            customer,
            currentDebtAR: includeDebt ? customer.TotalDebt : 0m,
            status: "Active",
            invoices: invoices,
            payments: payments,
            debtOrderCount: includeDebt ? debtOrderCount : 0,
            totalDebtPurchased: includeDebt ? totalDebtPurchased : 0m);
    }

    [MapProperty(nameof(Customer.Name), nameof(CustomerResponse.FullName))]
    [MapProperty(nameof(Customer.Phone), nameof(CustomerResponse.PhoneNumber))]
    [MapProperty(nameof(Customer.RewardPoints), nameof(CustomerResponse.LoyaltyPoints))]
    private static partial CustomerResponse MapCustomerCore(
        Customer customer,
        decimal currentDebtAR,
        string status,
        List<CustomerInvoiceSummaryResponse>? invoices,
        List<CustomerPaymentSummaryResponse>? payments,
        int debtOrderCount,
        decimal totalDebtPurchased);
}
