using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using MT_GRMS.Application.Auth.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Domain.Entities.System;
using MT_GRMS.Infrastructure.Persistence;
using Npgsql;

namespace MT_GRMS.Api.Filters;

/// <summary>
/// Attribute to enforce idempotency on sensitive financial actions.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public class RequireIdempotencyAttribute : TypeFilterAttribute
{
    public RequireIdempotencyAttribute(bool useProblemDetails = false, bool transactional = false) : base(typeof(IdempotencyFilter))
    {
        Arguments = [useProblemDetails, transactional];
    }
}

/// <summary>
/// Two-Phase Idempotency filter preventing double-spending and race conditions.
/// Phase 1: Claims key with PENDING status before action execution.
/// Phase 2: Marks COMPLETED on 2xx success, or deletes PENDING on 4xx/5xx/exceptions to allow retry.
/// Transactional actions commit their business writes and completion record together.
/// </summary>
public class IdempotencyFilter : IAsyncActionFilter
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenantContext;
    private readonly bool _useProblemDetails;
    private readonly bool _transactional;

    public IdempotencyFilter(AppDbContext context, ITenantContext tenantContext, bool useProblemDetails = false, bool transactional = false)
    {
        _context = context;
        _tenantContext = tenantContext;
        _useProblemDetails = useProblemDetails;
        _transactional = transactional;
    }

    /// <summary>
    /// Executes the two-phase idempotency pipeline.
    /// </summary>
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var existingTransaction = _transactional && _context.Database.IsRelational()
            ? _context.Database.CurrentTransaction
            : null;
        await using var ownedTransaction = existingTransaction == null && _transactional && _context.Database.IsRelational()
            ? await _context.Database.BeginTransactionAsync(context.HttpContext.RequestAborted)
            : null;
        var currentTransaction = ownedTransaction ?? existingTransaction;

        var completed = await ExecuteRequestAsync(context, next, currentTransaction, cleanupOnFailure: currentTransaction == null);
        if (ownedTransaction != null && completed)
            await ownedTransaction.CommitAsync(context.HttpContext.RequestAborted);
    }

    private async Task<bool> ExecuteRequestAsync(
        ActionExecutingContext context,
        ActionExecutionDelegate next,
        IDbContextTransaction? currentTransaction,
        bool cleanupOnFailure)
    {
        var httpContext = context.HttpContext;
        var req = httpContext.Request;

        if (!req.Headers.TryGetValue("Idempotency-Key", out var keyValues) || string.IsNullOrWhiteSpace(keyValues.ToString()))
        {
            context.Result = BuildErrorResult(
                httpContext,
                StatusCodes.Status400BadRequest,
                "IDEMPOTENCY_KEY_REQUIRED",
                "Thiếu khóa chống trùng lặp",
                "Yêu cầu bắt buộc cung cấp Header 'Idempotency-Key' (UUID) để bảo đảm chống trùng lặp giao dịch tài chính.");
            return false;
        }

        var key = keyValues.ToString().Trim();
        var endpoint = $"{req.Method}:{req.Path}";
        var payloadHash = ComputePayloadHash(context.ActionArguments);

        var tenantId = !string.IsNullOrWhiteSpace(_tenantContext.CurrentTenantId)
            ? _tenantContext.CurrentTenantId
            : (httpContext.User.FindFirst("tenant_id")?.Value ?? "ANONYMOUS_SCOPE");
        var userGuid = _tenantContext.CurrentUserId;
        var claimUserId = httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? httpContext.User.FindFirst("sub")?.Value;
        var actorScope = !string.IsNullOrWhiteSpace(claimUserId)
            ? claimUserId
            : (userGuid != Guid.Empty ? userGuid.ToString() : ResolveAnonymousScope(context.ActionArguments));
        var scopedKey = ComposeScopedKey(actorScope, key);

        // Phase 1: Check existing record or claim lock
        var existingRecord = await _context.IdempotencyRecords
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(r => !r.IsDeleted && r.TenantId == tenantId && r.Endpoint == endpoint && r.Key == scopedKey);

        if (existingRecord != null)
        {
            if (HandleExistingRecord(context, httpContext, existingRecord, payloadHash))
            {
                return false;
            }

            // Stale PENDING lock cleaned up -> proceed to re-claim
            _context.IdempotencyRecords.Remove(existingRecord);
            await _context.SaveChangesAsync();
        }

        var pendingRecord = new IdempotencyRecord
        {
            TenantId = tenantId,
            UserId = userGuid != Guid.Empty ? userGuid : null,
            Key = scopedKey,
            Endpoint = endpoint,
            PayloadHash = payloadHash,
            Status = "PENDING",
            StatusCode = 0,
            ResponseJson = string.Empty,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5)
        };

        if (!await TryClaimPendingLockAsync(context, httpContext, currentTransaction, pendingRecord, tenantId, endpoint, scopedKey, payloadHash))
        {
            return false;
        }

        // Phase 2: Execute action and finalize or rollback lock
        return await ExecuteAndFinalizeAsync(context, next, pendingRecord, cleanupOnFailure);
    }

    private static string ResolveAnonymousScope(IDictionary<string, object?> actionArguments)
    {
        var regReq = actionArguments.Values.OfType<RegisterTenantRequest>().FirstOrDefault();
        if (regReq != null)
        {
            var raw = !string.IsNullOrWhiteSpace(regReq.ChallengeId)
                ? $"ch:{regReq.ChallengeId.Trim()}"
                : $"em:{regReq.Email?.Trim().ToLowerInvariant() ?? string.Empty}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant()[..16];
            return $"anon:{hash}";
        }

        return "anonymous";
    }

    private static string ComposeScopedKey(string actorScope, string key)
    {
        var combined = $"{actorScope}:{key}";
        if (combined.Length <= 100) return combined;
        var actorHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(actorScope))).ToLowerInvariant()[..16];
        var truncatedKey = key.Length > 80 ? key[..80] : key;
        return $"{actorHash}:{truncatedKey}";
    }

    private static string ComputePayloadHash(IDictionary<string, object?> actionArguments)
    {
        var serializableArgs = actionArguments
            .Where(kvp => !(kvp.Value is CancellationToken))
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        var payloadString = JsonSerializer.Serialize(serializableArgs);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payloadString))).ToLowerInvariant();
    }

    private bool HandleExistingRecord(ActionExecutingContext context, HttpContext httpContext, IdempotencyRecord record, string payloadHash)
    {
        if (record.Status == "PENDING")
        {
            if (record.ExpiresAtUtc >= DateTime.UtcNow)
            {
                context.Result = BuildErrorResult(
                    httpContext,
                    StatusCodes.Status409Conflict,
                    "IDEMPOTENCY_IN_PROGRESS",
                    "Giao dịch đang xử lý",
                    "Giao dịch đang được xử lý bởi một yêu cầu song song. Vui lòng không gửi lại yêu cầu lúc này.");
                return true;
            }

            // Lock is stale / expired due to server crash -> allow cleanup and reclaim
            return false;
        }

        // Status is COMPLETED
        if (record.PayloadHash != payloadHash)
        {
            context.Result = BuildErrorResult(
                httpContext,
                StatusCodes.Status409Conflict,
                "IDEMPOTENCY_PAYLOAD_MISMATCH",
                "Xung đột khóa Idempotency-Key",
                "Xung đột Idempotency-Key: Khóa này đã được sử dụng với nội dung payload khác.");
            return true;
        }

        context.Result = new ContentResult
        {
            Content = record.ResponseJson,
            ContentType = "application/json",
            StatusCode = record.StatusCode
        };
        return true;
    }

    private async Task<bool> TryClaimPendingLockAsync(
        ActionExecutingContext context,
        HttpContext httpContext,
        IDbContextTransaction? currentTransaction,
        IdempotencyRecord pendingRecord,
        string tenantId,
        string endpoint,
        string scopedKey,
        string payloadHash)
    {
        const string savepointName = "sp_idempotency_insert";
        var savepointCreated = false;
        try
        {
            if (currentTransaction != null && currentTransaction.SupportsSavepoints)
            {
                await currentTransaction.CreateSavepointAsync(savepointName, httpContext.RequestAborted);
                savepointCreated = true;
            }

            _context.IdempotencyRecords.Add(pendingRecord);
            await _context.SaveChangesAsync(httpContext.RequestAborted);

            if (savepointCreated && currentTransaction != null)
            {
                await currentTransaction.ReleaseSavepointAsync(savepointName, httpContext.RequestAborted);
            }

            return true;
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            if (savepointCreated && currentTransaction != null)
            {
                await currentTransaction.RollbackToSavepointAsync(savepointName, httpContext.RequestAborted);
            }

            // Concurrent race condition caught by Unique Constraint
            _context.Entry(pendingRecord).State = EntityState.Detached;
            var racedRecord = await _context.IdempotencyRecords
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    r => !r.IsDeleted && r.TenantId == tenantId && r.Endpoint == endpoint && r.Key == scopedKey,
                    httpContext.RequestAborted);

            if (racedRecord != null && racedRecord.Status == "COMPLETED")
            {
                if (racedRecord.PayloadHash != payloadHash)
                {
                    context.Result = BuildErrorResult(
                        httpContext,
                        StatusCodes.Status409Conflict,
                        "IDEMPOTENCY_PAYLOAD_MISMATCH",
                        "Xung đột khóa Idempotency-Key",
                        "Xung đột Idempotency-Key: Khóa này đã được sử dụng với nội dung payload khác.");
                    return false;
                }

                context.Result = new ContentResult
                {
                    Content = racedRecord.ResponseJson,
                    ContentType = "application/json",
                    StatusCode = racedRecord.StatusCode
                };
                return false;
            }

            context.Result = BuildErrorResult(
                httpContext,
                StatusCodes.Status409Conflict,
                "IDEMPOTENCY_IN_PROGRESS",
                "Giao dịch đang xử lý",
                "Giao dịch đang được xử lý bởi một yêu cầu song song. Vui lòng không gửi lại yêu cầu lúc này.");
            return false;
        }
        catch (DbUpdateException)
        {
            if (savepointCreated && currentTransaction != null)
            {
                await currentTransaction.RollbackToSavepointAsync(savepointName, httpContext.RequestAborted);
            }
            throw;
        }
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex)
    {
        if (ex.InnerException is PostgresException pgEx)
        {
            return pgEx.SqlState == PostgresErrorCodes.UniqueViolation;
        }

        var message = ex.InnerException?.Message ?? ex.Message;
        return message.Contains("23505", StringComparison.Ordinal) ||
               message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase);
    }

    private IActionResult BuildErrorResult(HttpContext httpContext, int statusCode, string code, string title, string detail)
    {
        if (!_useProblemDetails)
        {
            var apiResp = new ApiResponse<string>
            {
                Success = false,
                Message = detail,
                ErrorCode = code
            };
            return statusCode == StatusCodes.Status409Conflict
                ? new ConflictObjectResult(apiResp)
                : new BadRequestObjectResult(apiResp);
        }

        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = httpContext.Request.Path
        };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = httpContext.TraceIdentifier;

        return new ObjectResult(problem)
        {
            StatusCode = statusCode
        };
    }

    private async Task<bool> ExecuteAndFinalizeAsync(
        ActionExecutingContext context,
        ActionExecutionDelegate next,
        IdempotencyRecord pendingRecord,
        bool cleanupOnFailure)
    {
        ActionExecutedContext executedContext;
        try
        {
            executedContext = await next();
        }
        catch (Exception)
        {
            if (cleanupOnFailure) await SafeRemovePendingRecordAsync(pendingRecord);
            throw;
        }

        if (executedContext.Exception != null && !executedContext.ExceptionHandled)
        {
            if (cleanupOnFailure) await SafeRemovePendingRecordAsync(pendingRecord);
            return false;
        }

        if (executedContext.Result is ObjectResult objectResult && (objectResult.StatusCode is null or (>= 200 and < 300)))
        {
            pendingRecord.Status = "COMPLETED";
            pendingRecord.StatusCode = objectResult.StatusCode ?? 200;
            var jsonOptions = context.HttpContext.RequestServices?.GetService<IOptions<JsonOptions>>()?.Value.JsonSerializerOptions
                ?? new JsonSerializerOptions(JsonSerializerDefaults.Web);
            pendingRecord.ResponseJson = JsonSerializer.Serialize(objectResult.Value, jsonOptions);
            pendingRecord.ExpiresAtUtc = DateTime.UtcNow.AddHours(24);
            await _context.SaveChangesAsync();
            return true;
        }

        if (cleanupOnFailure) await SafeRemovePendingRecordAsync(pendingRecord);
        return false;
    }

    private async Task SafeRemovePendingRecordAsync(IdempotencyRecord pendingRecord)
    {
        try
        {
            // The action may have rolled back financial writes on this same DbContext.
            _context.ChangeTracker.Clear();
            _context.IdempotencyRecords.Remove(pendingRecord);
            await _context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to remove pending idempotency record: {ex.Message}");
        }
    }
}
