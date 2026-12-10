using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Api.Middlewares;

public class ExceptionHandlingMiddleware
{
    private static readonly HashSet<string> ConflictErrorCodes = new(StringComparer.Ordinal)
    {
        "CONFLICT",
        "DUPLICATE_KEY",
        "DUPLICATE_CODE",
        "DUPLICATE_BARCODE",
        "DUPLICATE_CITIZEN_ID",
        "DUPLICATE_PHONE",
        "PHONE_EXISTS",
        "DUPLICATE_USERNAME",
        "DUPLICATE_BANK_ACCOUNT",
        "PRODUCT_ALREADY_ASSIGNED_TO_SUPPLIER",
        "SHIFT_ALREADY_OPEN",
        "SHIFT_CLOSING_LOCKDOWN",
        "STOCKTAKE_STALE_SNAPSHOT",
        "ORDER_HAS_SUBMITTED_EINVOICE",
        "ORDER_HAS_ACTIVE_EINVOICE",
        "ORDER_HAS_EINVOICE",
        "TAX_PERIOD_LOCKED",
        "CASH_FUND_ALREADY_EXISTS",
        "CASH_FUND_CANNOT_DEACTIVATE",
        "ACCOUNT_HAS_NONZERO_BALANCE",
        "FINANCE_ACCOUNT_SHIFT_OPEN",
        "FINANCE_ACCOUNT_UNCONFIRMED_SHIFT",
        "FINANCE_ACCOUNT_HAS_TRANSACTIONS",
        "FINANCE_ACCOUNT_IDENTITY_LOCKED",
        "ACCOUNT_TYPE_IMMUTABLE",
        "CONCURRENCY_CONFLICT",
        "BRANCH_HAS_OPEN_TRANSFERS",
        "TRANSFER_INVALID_STATE"
    };

    private static readonly Dictionary<string, string> ExactUniqueConstraintMessages = new(StringComparer.Ordinal)
    {
        ["IX_Suppliers_TenantId_BranchId_Phone_Active"] = "Số điện thoại đã tồn tại trong chi nhánh này.",
        ["IX_Suppliers_TenantId_Code"] = "Mã nhà cung cấp đã tồn tại. Vui lòng tải lại và thử lại.",
        ["UX_CashbookEntries_Tenant_EntryCode"] = "Mã phiếu này đã tồn tại trong sổ quỹ. Vui lòng nhập mã khác hoặc để trống để hệ thống tự sinh.",
        ["UX_CashbookEntries_OperationLeg"] = "Giao dịch chuyển quỹ nội bộ này đã được ghi nhận trước đó.",
        ["UX_EInvoices_Tenant_ReferenceCode"] = "Mã tham chiếu hóa đơn điện tử này đã tồn tại trong cửa hàng.",
        ["UX_EInvoices_Tenant_OrderId_Original"] = "Đơn hàng này đã có hóa đơn điện tử gốc. Vui lòng xem lại hoặc lập hóa đơn điều chỉnh.",
        ["UX_EInvoices_Tenant_Symbol_Number"] = "Số hóa đơn và ký hiệu hóa đơn này đã tồn tại trong cửa hàng.",
        ["UX_TaxPeriodFilings_Tenant_Year_Quarter"] = "Trạng thái nộp tờ khai cho kỳ tính thuế này đã được ghi nhận trước đó.",
        ["IX_FinanceAccounts_OneActiveCashFundPerBranch"] = "Chi nhánh đã có Két sắt đang hoạt động. Mỗi chi nhánh chỉ duy trì đúng 01 Két sắt.",
        ["UX_FinanceAccounts_Tenant_Bank_AccountNumber"] = "Số tài khoản ngân hàng này đã tồn tại trong cửa hàng.",
        ["UX_BranchStocks_UniqueLot"] = "Lô tồn kho này đã được cập nhật đồng thời bởi giao dịch khác. Vui lòng thử lại.",
        ["UX_Transfers_Tenant_Code"] = "Mã phiếu điều chuyển bị trùng lặp. Vui lòng thử lại.",
        ["UX_TransferDetails_Transfer_SourceStock"] = "Mỗi lô tồn kho chỉ được xuất hiện một lần trong cùng phiếu điều chuyển.",
        ["IX_Customers_TenantID_Phone"] = "Số điện thoại này đã được sử dụng cho một khách hàng khác.",
        ["IX_Customers_TenantID_CustomerCode"] = "Mã khách hàng bị trùng lặp. Vui lòng thử lại."
    };

    private static readonly (string Token, string Message)[] PartialUniqueConstraintMessages =
    [
        ("IX_Users_Phone", "Số điện thoại này đã được đăng ký tài khoản."),
        ("IX_Users_Email", "Địa chỉ email này đã được sử dụng trong hệ thống."),
        ("IX_Users_UserName", "Tên đăng nhập hoặc số điện thoại này đã tồn tại."),
        ("IX_Tenants", "Tên cửa hàng hoặc mã cửa hàng đã tồn tại."),
        ("IX_Branches", "Mã chi nhánh bị trùng lặp trong cửa hàng."),
        ("IX_Payslips", "Bảng lương kỳ này đang được khởi tạo hoặc mã phiếu lương bị trùng. Vui lòng tải lại trang và thử lại.")
    ];

    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;
    private readonly IHostEnvironment _env;

    public ExceptionHandlingMiddleware(
        RequestDelegate next,
        ILogger<ExceptionHandlingMiddleware> logger,
        IHostEnvironment env)
    {
        _next = next;
        _logger = logger;
        _env = env;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            _logger.LogInformation("Request was canceled by the client.");
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        if (exception is OperationCanceledException || context.RequestAborted.IsCancellationRequested)
        {
            _logger.LogInformation("Request was canceled by the client.");
            return;
        }

        var statusCode = (int)HttpStatusCode.InternalServerError;
        ApiResponse<object> apiResponse;

        switch (exception)
        {
            case BusinessException businessEx:
                statusCode = ResolveBusinessExceptionStatusCode(businessEx.ErrorCode);
                apiResponse = ApiResponse<object>.Fail(businessEx.ErrorCode, businessEx.Message, statusCode);
                _logger.LogWarning(businessEx, "Business exception occurred: {Message}", businessEx.Message);
                break;

            case Exception ex when TryFindPostgresConflict(ex, out var pgConflictEx):
                statusCode = (int)HttpStatusCode.Conflict;
                apiResponse = ApiResponse<object>.Fail(
                    "CONCURRENT_CONFLICT",
                    "Dữ liệu đang được xử lý đồng thời bởi một giao dịch khác. Vui lòng thử lại.",
                    statusCode);
                _logger.LogWarning(ex, "PostgreSQL serialization/deadlock conflict ({SqlState})", pgConflictEx!.SqlState);
                break;

            case Npgsql.NpgsqlException npgsqlEx:
                statusCode = (int)HttpStatusCode.ServiceUnavailable;
                apiResponse = ApiResponse<object>.Fail(
                    "DATABASE_UNAVAILABLE",
                    "Không thể kết nối cơ sở dữ liệu lúc này. Vui lòng thử lại sau ít phút.",
                    statusCode);
                _logger.LogError(npgsqlEx, "PostgreSQL connection/execution failure");
                break;

            case InvalidOperationException invEx when IsTransientDatabaseFailure(invEx):
                statusCode = (int)HttpStatusCode.ServiceUnavailable;
                apiResponse = ApiResponse<object>.Fail(
                    "DATABASE_UNAVAILABLE",
                    "Kết nối cơ sở dữ liệu tạm thời bị gián đoạn. Vui lòng thử lại sau ít phút.",
                    statusCode);
                _logger.LogError(invEx, "Transient EF Core database failure");
                break;

            case InvalidOperationException invEx:
                statusCode = (int)HttpStatusCode.UnprocessableEntity;
                apiResponse = ApiResponse<object>.Fail("INVALID_OPERATION", invEx.Message, statusCode);
                _logger.LogWarning(invEx, "Invalid operation occurred: {Message}", invEx.Message);
                break;

            case ArgumentException argEx:
                statusCode = (int)HttpStatusCode.BadRequest;
                apiResponse = ApiResponse<object>.Fail("BAD_REQUEST", argEx.Message, statusCode);
                _logger.LogWarning(argEx, "Invalid argument: {Message}", argEx.Message);
                break;

            case UnauthorizedAccessException unauthEx:
                var isAuthenticated = context.User?.Identity?.IsAuthenticated == true;
                statusCode = isAuthenticated
                    ? (int)HttpStatusCode.Forbidden
                    : (int)HttpStatusCode.Unauthorized;
                apiResponse = ApiResponse<object>.Fail(
                    isAuthenticated ? "FORBIDDEN" : "UNAUTHORIZED",
                    unauthEx.Message,
                    statusCode);
                _logger.LogWarning(unauthEx, "Access denied ({StatusCode}): {Message}", statusCode, unauthEx.Message);
                break;

            case FluentValidation.ValidationException valEx:
                statusCode = (int)HttpStatusCode.BadRequest;
                var firstValidationMsg = valEx.Errors?.FirstOrDefault()?.ErrorMessage;
                if (string.IsNullOrWhiteSpace(firstValidationMsg))
                {
                    firstValidationMsg = valEx.Message;
                }
                apiResponse = ApiResponse<object>.Fail("VALIDATION_ERROR", firstValidationMsg, statusCode);
                _logger.LogWarning(valEx, "Validation exception occurred: {Message}", firstValidationMsg);
                break;

            case KeyNotFoundException keyNotFoundEx:
                statusCode = (int)HttpStatusCode.NotFound;
                apiResponse = ApiResponse<object>.Fail(ErrorCodes.NotFound, keyNotFoundEx.Message, statusCode);
                _logger.LogWarning(keyNotFoundEx, "Resource not found: {Message}", keyNotFoundEx.Message);
                break;

            case DbUpdateConcurrencyException concurrencyEx:
                statusCode = (int)HttpStatusCode.Conflict;
                apiResponse = ApiResponse<object>.Fail(
                    "CONCURRENCY_CONFLICT",
                    "Dữ liệu đã thay đổi trong lúc cập nhật. Vui lòng tải lại và thử lại.",
                    statusCode);
                _logger.LogWarning(concurrencyEx,
                    "Concurrency conflict on {Method} {Path}. Entries: {Entries}",
                    context.Request.Method,
                    context.Request.Path,
                    string.Join(", ", concurrencyEx.Entries.Select(entry =>
                        $"{entry.Metadata.ClrType.Name}({string.Join(",", entry.Metadata.FindPrimaryKey()?.Properties.Select(property => entry.Property(property.Name).CurrentValue) ?? [])})")));
                break;

            case DbUpdateException dbUpdateEx when dbUpdateEx.InnerException is Npgsql.PostgresException pgEx && pgEx.SqlState == "23505":
                statusCode = (int)HttpStatusCode.Conflict;
                var friendlyMsg = ResolveUniqueConstraintMessage(pgEx.ConstraintName);
                apiResponse = ApiResponse<object>.Fail("DUPLICATE_KEY", friendlyMsg, statusCode);
                _logger.LogWarning(dbUpdateEx, "Postgres unique constraint 23505: {Constraint}", pgEx.ConstraintName);
                break;

            case NotFoundException notFoundEx:
                statusCode = (int)HttpStatusCode.NotFound;
                apiResponse = ApiResponse<object>.Fail(ErrorCodes.NotFound, notFoundEx.Message, statusCode);
                _logger.LogWarning(notFoundEx, "Not found exception occurred: {Message}", notFoundEx.Message);
                break;

            default:
                statusCode = (int)HttpStatusCode.InternalServerError;
                // SEC-06: Ngăn chặn Information Disclosure trên môi trường Production/Staging
                var errorMessage = _env.IsDevelopment()
                    ? $"Lỗi: {exception.Message} | {exception.InnerException?.Message}"
                    : "Đã xảy ra lỗi hệ thống. Vui lòng liên hệ quản trị viên.";
                apiResponse = ApiResponse<object>.Fail(ErrorCodes.UnhandledError, errorMessage, statusCode);
                _logger.LogError(exception, "Unhandled exception occurred");
                break;
        }

        context.Response.ContentType = "application/json";
        context.Response.StatusCode = statusCode;

        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        await context.Response.WriteAsync(JsonSerializer.Serialize(apiResponse, options));
    }

    private static int ResolveBusinessExceptionStatusCode(string errorCode)
    {
        if (ConflictErrorCodes.Contains(errorCode)) return (int)HttpStatusCode.Conflict;
        if (errorCode == "FORBIDDEN") return (int)HttpStatusCode.Forbidden;
        return (int)HttpStatusCode.UnprocessableEntity;
    }

    private static string ResolveUniqueConstraintMessage(string? constraintName)
    {
        if (string.IsNullOrWhiteSpace(constraintName))
            return "Dữ liệu bị trùng lặp trong hệ thống (vi phạm ràng buộc duy nhất).";

        if (ExactUniqueConstraintMessages.TryGetValue(constraintName, out var exact))
            return exact;

        foreach (var (token, message) in PartialUniqueConstraintMessages)
        {
            if (constraintName.Contains(token, StringComparison.OrdinalIgnoreCase))
                return message;
        }

        return "Dữ liệu bị trùng lặp trong hệ thống (vi phạm ràng buộc duy nhất).";
    }

    private static bool TryFindPostgresConflict(Exception exception, out Npgsql.PostgresException? pgEx)
    {
        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current is Npgsql.PostgresException postgresEx && postgresEx.SqlState is "40001" or "40P01")
            {
                pgEx = postgresEx;
                return true;
            }
        }
        pgEx = null;
        return false;
    }

    private static bool IsTransientDatabaseFailure(Exception exception)
    {
        for (var current = exception.InnerException; current != null; current = current.InnerException)
        {
            if (current is Npgsql.NpgsqlException or TimeoutException or System.Net.Sockets.SocketException)
            {
                return true;
            }
        }
        return false;
    }
}
