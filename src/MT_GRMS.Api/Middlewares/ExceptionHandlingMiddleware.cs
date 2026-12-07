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
                statusCode = businessEx.ErrorCode switch
                {
                    "CONFLICT" or "DUPLICATE_KEY" or "DUPLICATE_CODE" or "DUPLICATE_BARCODE" or "DUPLICATE_CITIZEN_ID" or "DUPLICATE_PHONE" or "DUPLICATE_USERNAME" or "PRODUCT_ALREADY_ASSIGNED_TO_SUPPLIER" or "SHIFT_ALREADY_OPEN" or "SHIFT_CLOSING_LOCKDOWN" or "STOCKTAKE_STALE_SNAPSHOT" or "ORDER_HAS_SUBMITTED_EINVOICE" or "ORDER_HAS_ACTIVE_EINVOICE" or "ORDER_HAS_EINVOICE" or "TAX_PERIOD_LOCKED" => (int)HttpStatusCode.Conflict,
                    "FORBIDDEN" => (int)HttpStatusCode.Forbidden,
                    _ => (int)HttpStatusCode.UnprocessableEntity
                };
                apiResponse = ApiResponse<object>.Fail(businessEx.ErrorCode, businessEx.Message, statusCode);
                _logger.LogWarning(businessEx, "Business exception occurred: {Message}", businessEx.Message);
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
                var friendlyMsg = pgEx.ConstraintName switch
                {
                    "IX_Suppliers_TenantId_BranchId_Phone_Active" => "Số điện thoại đã tồn tại trong chi nhánh này.",
                    "IX_Suppliers_TenantId_Code" => "Mã nhà cung cấp đã tồn tại. Vui lòng tải lại và thử lại.",
                    var c when c != null && c.Contains("IX_Users_Phone", StringComparison.OrdinalIgnoreCase) => "Số điện thoại này đã được đăng ký tài khoản.",
                    var c when c != null && c.Contains("IX_Users_Email", StringComparison.OrdinalIgnoreCase) => "Địa chỉ email này đã được sử dụng trong hệ thống.",
                    var c when c != null && c.Contains("IX_Users_UserName", StringComparison.OrdinalIgnoreCase) => "Tên đăng nhập hoặc số điện thoại này đã tồn tại.",
                    var c when c != null && c.Contains("IX_Tenants", StringComparison.OrdinalIgnoreCase) => "Tên cửa hàng hoặc mã cửa hàng đã tồn tại.",
                    var c when c != null && c.Contains("IX_Branches", StringComparison.OrdinalIgnoreCase) => "Mã chi nhánh bị trùng lặp trong cửa hàng.",
                    var c when c != null && c.Contains("IX_Payslips", StringComparison.OrdinalIgnoreCase) => "Bảng lương kỳ này đang được khởi tạo hoặc mã phiếu lương bị trùng. Vui lòng tải lại trang và thử lại.",
                    "UX_CashbookEntries_Tenant_EntryCode" => "Mã phiếu này đã tồn tại trong sổ quỹ. Vui lòng nhập mã khác hoặc để trống để hệ thống tự sinh.",
                    "UX_CashbookEntries_OperationLeg" => "Giao dịch chuyển quỹ nội bộ này đã được ghi nhận trước đó.",
                    "UX_EInvoices_Tenant_ReferenceCode" => "Mã tham chiếu hóa đơn điện tử này đã tồn tại trong cửa hàng.",
                    "UX_EInvoices_Tenant_OrderId_Original" => "Đơn hàng này đã có hóa đơn điện tử gốc. Vui lòng xem lại hoặc lập hóa đơn điều chỉnh.",
                    "UX_EInvoices_Tenant_Symbol_Number" => "Số hóa đơn và ký hiệu hóa đơn này đã tồn tại trong cửa hàng.",
                    "UX_TaxPeriodFilings_Tenant_Year_Quarter" => "Trạng thái nộp tờ khai cho kỳ tính thuế này đã được ghi nhận trước đó.",
                    _ => "Dữ liệu bị trùng lặp trong hệ thống (vi phạm ràng buộc duy nhất)."
                };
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
