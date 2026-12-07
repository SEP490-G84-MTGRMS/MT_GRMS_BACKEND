using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.PosOrders;
using MT_GRMS.Application.PosOrders.Dtos;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Workers;

/// <summary>
/// Worker chạy nền mỗi 30 giây xử lý 2 nhóm đơn giữ tồn quá hạn:
/// 1. Đơn chờ chuyển khoản VietQR (Status = PendingPayment): tự hủy &amp; hoàn kho sau 5 phút nếu chưa có tiền vào.
/// 2. Tab giữ hàng POS (Status = Draft): tự nhả &amp; hoàn kho sau 15 phút không có thao tác sửa giỏ.
/// </summary>
public sealed class PendingPaymentExpirationWorker(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<PendingPaymentExpirationWorker> logger,
    TimeProvider? timeProvider = null) : BackgroundService
{
    private const long SchedulerLockId = 0x4D5447524D531020;
    private const int DefaultTimeoutMinutes = 5;
    private const int DefaultHoldTimeoutMinutes = 15;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        try
        {
            do
            {
                try
                {
                    await CancelExpiredPendingOrdersAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Unable to process expired PendingPayment orders.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful host shutdown
        }
    }

    /// <summary>Quét và xử lý toàn bộ đơn PendingPayment quá hạn 5 phút, sau đó nhả các Hold Tab Draft quá hạn 15 phút.</summary>
    public async Task<int> CancelExpiredPendingOrdersAsync(CancellationToken ct = default)
    {
        var configuredTimeout = configuration.GetValue<int?>("Payments:PendingOrderTimeoutMinutes");
        var timeoutMinutes = DefaultTimeoutMinutes;
        if (configuredTimeout.HasValue && configuredTimeout.Value >= 1)
        {
            timeoutMinutes = configuredTimeout.Value;
        }

        var utcNow = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var cutoffUtc = utcNow.AddMinutes(-timeoutMinutes);

        // Bước 1: Quét đơn PendingPayment quá hạn chưa nhận bất kỳ đồng nào (DepositAmount <= 0 và chưa có PaymentTransactions)
        // Lưu ý: đơn khách chuyển thiếu (PARTIALLY_PAID, DepositAmount > 0) sẽ KHÔNG bị tự hủy để thu ngân thu phần còn thiếu.
        List<ExpiredPendingOrderCandidate> candidates;
        using (var scanScope = scopes.CreateScope())
        {
            var db = scanScope.ServiceProvider.GetRequiredService<AppDbContext>();
            candidates = await db.Orders
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(o => !o.IsDeleted
                    && o.Status == "PendingPayment"
                    && o.PaymentStatus == "PENDING_PAYMENT"
                    && o.DepositAmount <= 0m
                    && o.CreatedAt <= cutoffUtc
                    && !db.PaymentTransactions.IgnoreQueryFilters()
                        .Any(tx => !tx.IsDeleted && tx.OrderId == o.Id && tx.AmountIn > 0m))
                .OrderBy(o => o.CreatedAt)
                .Select(o => new ExpiredPendingOrderCandidate(o.Id, o.TenantId, o.OrderCode))
                .Take(50)
                .ToListAsync(ct);
        }

        var cancelledCount = 0;
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var cancelled = await CancelSingleCandidateAsync(candidate, timeoutMinutes, cutoffUtc, ct);
                if (cancelled)
                {
                    cancelledCount++;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(
                    ex,
                    "Failed to auto-cancel expired PendingPayment order {OrderCode} ({OrderId}) for tenant {TenantId}.",
                    candidate.OrderCode,
                    candidate.Id,
                    candidate.TenantId);
            }
        }

        // Bước 2: Sau khi quét đơn chờ VietQR, tiếp tục nhả các Hold Tab (Draft) bỏ quên quá 15 phút
        return cancelledCount + await ReleaseExpiredHoldOrdersAsync(utcNow, ct);
    }

    /// <summary>Tự động hoàn kho và đóng các tab giữ hàng nháp (Status=Draft) không tương tác quá 15 phút.</summary>
    private async Task<int> ReleaseExpiredHoldOrdersAsync(DateTime utcNow, CancellationToken ct)
    {
        var configuredHold = configuration.GetValue<int?>("Payments:HoldOrderTimeoutMinutes");
        var holdTimeoutMinutes = DefaultHoldTimeoutMinutes;
        if (configuredHold.HasValue && configuredHold.Value >= 1)
        {
            holdTimeoutMinutes = configuredHold.Value;
        }
        var holdCutoffUtc = utcNow.AddMinutes(-holdTimeoutMinutes);

        // Dùng (UpdatedAt ?? CreatedAt) để mỗi lần thu ngân thêm/sửa món thì bộ đếm 15 phút được làm mới
        List<ExpiredPendingOrderCandidate> holdCandidates;
        using (var scanScope = scopes.CreateScope())
        {
            var db = scanScope.ServiceProvider.GetRequiredService<AppDbContext>();
            holdCandidates = await db.Orders
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(o => !o.IsDeleted
                    && o.Status == "Draft"
                    && o.PaymentStatus == "DRAFT"
                    && (o.UpdatedAt ?? o.CreatedAt) <= holdCutoffUtc)
                .OrderBy(o => o.UpdatedAt ?? o.CreatedAt)
                .Select(o => new ExpiredPendingOrderCandidate(o.Id, o.TenantId, o.OrderCode))
                .Take(50)
                .ToListAsync(ct);
        }

        var releasedCount = 0;
        foreach (var candidate in holdCandidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var scope = scopes.CreateScope();
                var services = scope.ServiceProvider;
                var tenantContext = services.GetRequiredService<ITenantContext>();
                tenantContext.SetContext(candidate.TenantId, Guid.Empty, null);
                tenantContext.SetRole(SystemRoles.StoreOwner);

                // Gọi ReleaseHoldOrderAsync với isSystemTimeout = true để hoàn tồn về đúng lô BranchStocks và bắn SignalR BranchStockUpdated
                var orderService = services.GetRequiredService<IOrderService>();
                if (await orderService.ReleaseHoldOrderAsync(candidate.Id, isSystemTimeout: true, ct))
                {
                    releasedCount++;
                    logger.LogInformation(
                        "Auto-released expired POS hold order {OrderCode} ({OrderId}) for tenant {TenantId} after {TimeoutMinutes} minutes.",
                        candidate.OrderCode, candidate.Id, candidate.TenantId, holdTimeoutMinutes);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Failed to auto-release expired POS hold order {OrderCode} ({OrderId}).", candidate.OrderCode, candidate.Id);
            }
        }

        return releasedCount;
    }

    /// <summary>Hủy an toàn 1 đơn PendingPayment quá hạn trong transaction (có advisory lock chống chạy trùng nhiều server &amp; kiểm tra lại trước khi hủy).</summary>
    private async Task<bool> CancelSingleCandidateAsync(
        ExpiredPendingOrderCandidate candidate,
        int timeoutMinutes,
        DateTime cutoffUtc,
        CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        var tenantContext = services.GetRequiredService<ITenantContext>();
        tenantContext.SetContext(candidate.TenantId, Guid.Empty, null);
        tenantContext.SetRole(SystemRoles.StoreOwner);

        var db = services.GetRequiredService<AppDbContext>();
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        var orderService = services.GetRequiredService<IOrderService>();

        return await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            // Khóa advisory ở cấp PostgreSQL để tránh 2 instance backend cùng hủy 1 đơn tại cùng thời điểm
            if (db.Database.IsNpgsql() && !await db.Database.SqlQuery<bool>(
                    $"SELECT pg_try_advisory_xact_lock({SchedulerLockId}) AS \"Value\"").SingleAsync(token))
            {
                return false;
            }

            // Kiểm tra lại lần cuối trong transaction phòng trường hợp SePay webhook vừa ghi nhận tiền vào đúng lúc worker quét
            var stillEligible = await db.Orders
                .AsNoTracking()
                .AnyAsync(o => o.Id == candidate.Id
                    && !o.IsDeleted
                    && o.Status == "PendingPayment"
                    && o.PaymentStatus == "PENDING_PAYMENT"
                    && o.DepositAmount <= 0m
                    && o.CreatedAt <= cutoffUtc
                    && !db.PaymentTransactions.IgnoreQueryFilters()
                        .Any(tx => !tx.IsDeleted && tx.OrderId == o.Id && tx.AmountIn > 0m), token);

            if (!stillEligible)
            {
                return false;
            }

            // Gọi CancelOrderAsync để hoàn 100% tồn kho theo StockAllocationsJson, hoàn điểm/voucher và bắn SignalR BranchStockUpdated
            await orderService.CancelOrderAsync(
                candidate.Id,
                new CancelOrderRequest(
                    Reason: $"Tự động hủy đơn chờ chuyển khoản quá {timeoutMinutes} phút",
                    Note: "Hệ thống tự động hoàn trả tồn kho giữ tạm do hết thời gian chờ thanh toán.",
                    UserRole: SystemRoles.StoreOwner),
                token);

            logger.LogInformation(
                "Auto-cancelled expired PendingPayment order {OrderCode} ({OrderId}) for tenant {TenantId} after {TimeoutMinutes} minutes.",
                candidate.OrderCode,
                candidate.Id,
                candidate.TenantId,
                timeoutMinutes);
            return true;
        }, ct);
    }

    private sealed record ExpiredPendingOrderCandidate(Guid Id, string TenantId, string OrderCode);
}

