using MT_GRMS.Application.Common;
using MT_GRMS.Application.Expenses.Dtos;

namespace MT_GRMS.Application.Expenses;

public interface IExpenseService
{
    Task<ExpenseVoucherResponse> CreateExpenseAsync(CreateExpenseRequest request, CancellationToken ct = default);
    Task<ExpenseVoucherResponse> ApproveExpenseAsync(ApproveExpenseRequest request, CancellationToken ct = default);
    Task<ExpenseVoucherResponse> RejectExpenseAsync(RejectExpenseRequest request, CancellationToken ct = default);
    Task<ExpenseVoucherResponse> CancelExpenseAsync(CancelExpenseRequest request, CancellationToken ct = default);
    Task<ExpenseVoucherResponse> DisburseExpenseAsync(DisburseExpenseRequest request, CancellationToken ct = default);
    Task<ExpenseVoucherResponse> GetExpenseByIdAsync(Guid expenseId, CancellationToken ct = default);
    Task<List<ExpenseVoucherResponse>> GetExpensesAsync(Guid? branchId, DateTime? fromDate, DateTime? toDate, int page = 1, int pageSize = 50, CancellationToken ct = default);
    Task<PagedResult<ExpenseVoucherResponse>> GetExpensesPageAsync(
        Guid? branchId,
        DateTime? fromDate,
        DateTime? toDate,
        int page = 1,
        int pageSize = 50,
        string? keyword = null,
        string? category = null,
        string? status = null,
        string? quickStatus = null,
        CancellationToken ct = default);
    Task<PagedResult<ExpenseVoucherResponse>> GetExpensesPageAsync(
        Guid? branchId,
        DateTime? fromDate,
        DateTime? toDate,
        int page,
        int pageSize,
        string? keyword,
        string? category,
        string? status,
        string? quickStatus,
        bool? isTaxDeductible,
        CancellationToken ct = default);
    Task<ExpenseSummaryResponse> GetExpenseSummaryAsync(Guid? branchId, DateTime? fromDate, DateTime? toDate, CancellationToken ct = default);
    Task<List<ExpenseVoucherResponse>> GetPendingTriageAsync(Guid? branchId, CancellationToken ct = default);
    Task<ExpenseVoucherResponse> ResolveTriageAsync(Guid voucherId, ResolveTriageRequest request, CancellationToken ct = default);
    Task<ExpenseVoucherResponse> UpdateTaxDeductibilityAsync(Guid expenseId, bool isTaxDeductible, CancellationToken ct = default);
}