using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.SaaS.Dtos;
using MT_GRMS.Application.SaaS.Services;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Exceptions;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Infrastructure.Services;

public class WalletService : IWalletService
{
    private readonly AppDbContext _context;
    private readonly SePaySettings _sepaySettings;

    public WalletService(AppDbContext context, IOptions<SePaySettings> sepayOptions)
    {
        _context = context;
        _sepaySettings = sepayOptions.Value;
    }

    public async Task<TopupOrderResponse> CreateTopupOrderAsync(
        string tenantId,
        CreateTopupOrderRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Amount < 50000)
        {
            throw new ArgumentException("Số tiền nạp tối thiểu là 50.000 đ");
        }

        var tenant = await ResolveTenantAsync(tenantId, cancellationToken);
        if (tenant == null)
        {
            throw new KeyNotFoundException("Không tìm thấy thông tin gian hàng.");
        }

        var fixedCode = GetTenantTopupCode(tenant);
        var transferContent = $"WAL {fixedCode}";
        var orderCode = $"FIXED-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";

        var bankCode = _sepaySettings.BankCode?.Trim() ?? string.Empty;
        var accountNumber = _sepaySettings.AccountNumber?.Trim() ?? string.Empty;
        var accountName = _sepaySettings.AccountName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(bankCode)
            || string.IsNullOrWhiteSpace(accountNumber)
            || string.IsNullOrWhiteSpace(accountName))
        {
            throw new BusinessException(
                "SEPAY_CONFIG_MISSING",
                "Hệ thống chưa cấu hình đầy đủ tài khoản ngân hàng nhận tiền nạp ví (SePay: BankCode, AccountNumber, AccountName). Vui lòng cấu hình trước khi tạo mã QR.");
        }

        var bankName = !string.IsNullOrWhiteSpace(_sepaySettings.BankName)
            ? _sepaySettings.BankName.Trim()
            : bankCode;

        var qrUrl = $"https://qr.sepay.vn/img?acc={accountNumber}&bank={bankCode}&amount={(long)request.Amount}&des={Uri.EscapeDataString(transferContent)}";
        var expiresAt = DateTime.UtcNow.AddYears(10);

        return new TopupOrderResponse(
            OrderCode: orderCode,
            Amount: request.Amount,
            BankCode: bankCode,
            BankName: bankName,
            AccountNumber: accountNumber,
            AccountName: accountName,
            TransferContent: transferContent,
            QrUrl: qrUrl,
            ExpiresAt: expiresAt
        );
    }

    public async Task<TopupOrderStatusResponse?> GetTopupOrderStatusAsync(
        string tenantId,
        string orderCode,
        CancellationToken cancellationToken = default)
    {
        var tenant = await ResolveTenantAsync(tenantId, cancellationToken);
        if (tenant == null)
        {
            return null;
        }

        if (orderCode.StartsWith("FIXED-", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(orderCode[6..], out var sinceUnix))
        {
            var sinceUtc = DateTimeOffset.FromUnixTimeSeconds(sinceUnix).UtcDateTime;
            var latestSuccess = await _context.WalletTransactions.AsNoTracking()
                .Where(t => t.TenantId == tenant.Id && t.Type == "TOPUP" && t.Status == "SUCCESS"
                    && (t.CompletedAt ?? t.CreatedAt) >= sinceUtc)
                .OrderByDescending(t => t.CompletedAt ?? t.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);

            return new TopupOrderStatusResponse(
                OrderCode: orderCode,
                Status: latestSuccess != null ? "COMPLETED" : "PENDING",
                Amount: latestSuccess?.Amount ?? 0,
                NewBalance: tenant.WalletBalance,
                CompletedAt: latestSuccess?.CompletedAt
            );
        }

        var order = await _context.WalletTransactions.AsNoTracking()
            .SingleOrDefaultAsync(t => t.TenantId == tenant.Id && t.Type == "TOPUP"
                && t.OrderCode != null && t.OrderCode == orderCode, cancellationToken);
        if (order == null)
        {
            return null;
        }

        var status = order.Status switch
        {
            "SUCCESS" => "COMPLETED",
            "PENDING" when order.ExpiresAt <= DateTime.UtcNow => "EXPIRED",
            _ => order.Status
        };
        return new TopupOrderStatusResponse(
            OrderCode: order.OrderCode!,
            Status: status,
            Amount: status == "COMPLETED" ? order.Amount : order.RequestedAmount ?? order.Amount,
            NewBalance: tenant.WalletBalance,
            CompletedAt: order.CompletedAt
        );
    }

    public async Task<WalletBalanceResponse> GetWalletBalanceAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        var tenant = await ResolveTenantAsync(tenantId, cancellationToken);
        if (tenant == null)
        {
            return new WalletBalanceResponse(0, 0, 0);
        }

        var transactions = await _context.WalletTransactions
            .Where(t => t.TenantId == tenant.Id && t.Status == "SUCCESS")
            .ToListAsync(cancellationToken);

        var totalTopup = transactions
            .Where(t => t.Type == "TOPUP")
            .Sum(t => t.Amount);

        var totalSpent = transactions
            .Where(t => t.Type == "PURCHASE_PLAN" || t.Type == "UPGRADE_PLAN" || t.Type == "PURCHASE_ADDON")
            .Sum(t => t.Amount);

        return new WalletBalanceResponse(
            WalletBalance: tenant.WalletBalance,
            TotalTopup: totalTopup,
            TotalSpent: totalSpent
        );
    }

    public async Task<IReadOnlyList<WalletTransactionDto>> GetWalletTransactionsAsync(
        string tenantId,
        string? type = null,
        CancellationToken cancellationToken = default)
    {
        var tenant = await ResolveTenantAsync(tenantId, cancellationToken);
        if (tenant == null)
        {
            return Array.Empty<WalletTransactionDto>();
        }

        var query = _context.WalletTransactions
            .Where(t => t.TenantId == tenant.Id && t.Status == "SUCCESS");

        if (!string.IsNullOrWhiteSpace(type) && type != "ALL")
        {
            query = query.Where(t => t.Type == type);
        }

        return await query
            .OrderByDescending(t => t.CompletedAt ?? t.CreatedAt)
            .Select(t => new WalletTransactionDto(
                t.Id,
                t.TransactionCode,
                t.Type,
                t.Amount,
                t.BalanceBefore,
                t.BalanceAfter,
                t.Description,
                t.PaymentMethod,
                t.Status,
                t.ReferenceCode,
                t.CompletedAt ?? t.CreatedAt
            ))
            .ToListAsync(cancellationToken);
    }

    public async Task<SepayWebhookResult> ProcessSepayWebhookAsync(
        SepayWebhookPayload payload,
        CancellationToken cancellationToken = default)
    {
        if (payload.TransferType != null && !payload.TransferType.Equals("in", StringComparison.OrdinalIgnoreCase))
        {
            return new SepayWebhookResult(true, "Bỏ qua giao dịch tiền ra", null, null, 0);
        }

        if (payload.TransferAmount <= 0 || (payload.Id <= 0 && string.IsNullOrWhiteSpace(payload.ReferenceCode)))
        {
            return new SepayWebhookResult(false, "Thiếu thông tin giao dịch chuyển khoản hợp lệ.", null, null, 0);
        }

        var strategy = _context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (!_context.Database.IsRelational())
                    {
                        return await RecordSepayTransferAsync(payload, cancellationToken);
                    }

                    // Serialize webhook decisions across API instances. Other wallet writers
                    // are protected by the concurrency token on Tenant.WalletBalance.
                    _context.ChangeTracker.Clear();
                    await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
                    await _context.Database.ExecuteSqlRawAsync(
                        "SELECT pg_advisory_xact_lock(164711, 1)", cancellationToken);
                    var result = await RecordSepayTransferAsync(payload, cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return result;
                }
                catch (DbUpdateConcurrencyException) when (attempt < 2 && _context.Database.IsRelational())
                {
                    // Retry the entire operation with the newly committed balance.
                }
            }
        });
    }

    private async Task<SepayWebhookResult> RecordSepayTransferAsync(
        SepayWebhookPayload payload, CancellationToken cancellationToken)
    {
        long? sepayId = payload.Id > 0 ? payload.Id : null;
        var reference = string.IsNullOrWhiteSpace(payload.ReferenceCode)
            ? $"SEPAY-{payload.Id}"
            : payload.ReferenceCode.Trim();
        var existing = await _context.WalletTransactions.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.Type == "TOPUP" && (t.Status == "SUCCESS" || t.Status == "REVIEW")
                && (t.ReferenceCode == reference || (sepayId != null && t.SepayTransactionId == sepayId)),
                cancellationToken);
        if (existing != null)
        {
            return new SepayWebhookResult(true, "Giao dịch đã được xử lý trước đó (Idempotent)",
                existing.OrderCode ?? existing.ReconciliationOrderCode, existing.TenantId, existing.Amount);
        }

        var walMatch = Regex.Match(payload.Content ?? string.Empty,
            @"\bWAL[\s\-_]*([0-9A-Za-z][0-9A-Za-z\-_]*)", RegexOptions.IgnoreCase);
        var rawCode = walMatch.Groups[1].Value.ToUpperInvariant();
        var normalizedCode = NormalizeAlphaNumeric(rawCode);
        var transferContent = $"WAL {rawCode}";

        // 1. Ưu tiên khớp mã nạp cố định của gian hàng (đã chuẩn hóa bỏ dấu gạch/khoảng trắng để an toàn qua Napas247)
        Tenant? tenant = null;
        if (!string.IsNullOrEmpty(normalizedCode))
        {
            tenant = await _context.Tenants.SingleOrDefaultAsync(
                t => t.Code != "" && (t.Code.ToUpper() == rawCode
                    || t.Code.Replace("-", "").Replace("_", "").ToUpper() == normalizedCode),
                cancellationToken);

            if (tenant == null)
            {
                var emptyCodeTenants = await _context.Tenants
                    .Where(t => t.Code == "")
                    .ToListAsync(cancellationToken);
                tenant = emptyCodeTenants.SingleOrDefault(t => GetTenantTopupCode(t) == normalizedCode);
            }
        }

        // 2. Hỗ trợ đơn nạp cũ theo OrderCode (tương thích ngược)
        WalletTransaction? order = null;
        if (tenant == null && !string.IsNullOrEmpty(rawCode))
        {
            order = await _context.WalletTransactions
                .SingleOrDefaultAsync(t => t.Type == "TOPUP" && t.OrderCode != null
                    && (t.OrderCode == rawCode || t.OrderCode == normalizedCode || t.TransferContent == transferContent),
                    cancellationToken);
            if (order != null)
            {
                tenant = await _context.Tenants.FindAsync(new object[] { order.TenantId }, cancellationToken);
            }
        }

        // 3. Dự phòng trường hợp khách tự gõ mã có dấu '-' và ngân hàng tách thành khoảng trắng (VD: "WAL MD RETAIL 01")
        if (tenant == null && order == null && walMatch.Success)
        {
            var afterWal = (payload.Content ?? string.Empty)[(walMatch.Index + 3)..];
            var compactAfterWal = NormalizeAlphaNumeric(afterWal);
            if (compactAfterWal.Length >= 4)
            {
                var allTenants = await _context.Tenants.ToListAsync(cancellationToken);
                var matchedCandidates = allTenants
                    .Select(t => (Tenant: t, TopupCode: GetTenantTopupCode(t)))
                    .Where(x => x.TopupCode.Length >= 4 && compactAfterWal.StartsWith(x.TopupCode, StringComparison.Ordinal))
                    .OrderByDescending(x => x.TopupCode.Length)
                    .ToList();

                if (matchedCandidates.Count == 1
                    || (matchedCandidates.Count > 1 && matchedCandidates[0].TopupCode.Length > matchedCandidates[1].TopupCode.Length))
                {
                    tenant = matchedCandidates[0].Tenant;
                }
            }
        }

        if (tenant == null)
        {
            return new SepayWebhookResult(false, "Không xác định được gian hàng từ nội dung chuyển khoản.",
                !string.IsNullOrEmpty(normalizedCode) ? normalizedCode : rawCode, null, payload.TransferAmount);
        }

        var needsReview = order != null && order.Status != "PENDING" && order.Status != "EXPIRED";
        var walletTx = needsReview ? null : order;
        if (walletTx == null)
        {
            walletTx = new WalletTransaction
            {
                TenantId = tenant.Id,
                TransactionCode = $"WAL-{Guid.NewGuid():N}",
                Type = "TOPUP",
                ReconciliationOrderCode = needsReview ? order!.OrderCode : null
            };
            _context.WalletTransactions.Add(walletTx);
        }

        walletTx.Amount = payload.TransferAmount;
        walletTx.BalanceBefore = tenant.WalletBalance;
        if (!needsReview)
        {
            tenant.WalletBalance += payload.TransferAmount;
            walletTx.CompletedAt = DateTime.UtcNow;
        }

        walletTx.BalanceAfter = tenant.WalletBalance;
        walletTx.Status = needsReview ? "REVIEW" : "SUCCESS";
        walletTx.Description = needsReview
            ? "Khoản nạp dùng mã đơn đã hoàn tất hoặc đã hủy, chờ đối soát"
            : "Nạp tiền ví gian hàng qua VietQR SePay";
        walletTx.PaymentMethod = "VietQR";
        walletTx.ReferenceCode = reference;
        walletTx.SepayTransactionId = sepayId;
        walletTx.Metadata = JsonSerializer.Serialize(new
        {
            payload.Gateway,
            payload.AccountNumber,
            payload.TransactionDate,
            payload.Content,
            payload.TransferAmount
        });

        await _context.SaveChangesAsync(cancellationToken);
        return new SepayWebhookResult(true, needsReview ? "Đã lưu khoản chuyển chờ đối soát." : "Đã cộng tiền vào ví.",
            order?.OrderCode, tenant.Id, payload.TransferAmount);
    }

    public async Task DeductWalletAsync(
        string tenantId,
        decimal amount,
        string description,
        string referenceCode,
        CancellationToken cancellationToken = default)
    {
        var tenant = await ResolveTenantAsync(tenantId, cancellationToken);
        if (tenant == null)
        {
            throw new KeyNotFoundException("Không tìm thấy thông tin gian hàng.");
        }

        if (tenant.WalletBalance < amount)
        {
            throw new InvalidOperationException("INSUFFICIENT_WALLET_BALANCE");
        }

        var balanceBefore = tenant.WalletBalance;
        tenant.WalletBalance -= amount;
        var balanceAfter = tenant.WalletBalance;

        var txCode = $"SUB-{DateTime.UtcNow:yyyyMMdd}-{Random.Shared.Next(1000, 9999)}";
        var walletTx = new WalletTransaction
        {
            TenantId = tenant.Id,
            TransactionCode = txCode,
            Type = "PURCHASE_PLAN",
            Amount = amount,
            BalanceBefore = balanceBefore,
            BalanceAfter = balanceAfter,
            Description = description,
            PaymentMethod = "WALLET",
            Status = "SUCCESS",
            ReferenceCode = referenceCode
        };

        _context.WalletTransactions.Add(walletTx);
        await _context.SaveChangesAsync(cancellationToken);
    }

    private static string GetTenantTopupCode(Tenant tenant)
    {
        if (!string.IsNullOrWhiteSpace(tenant.Code))
        {
            var cleanCode = NormalizeAlphaNumeric(tenant.Code);
            if (!string.IsNullOrEmpty(cleanCode))
            {
                return cleanCode;
            }
        }

        var normalizedId = NormalizeAlphaNumeric(tenant.Id);
        return normalizedId.Length > 16 ? normalizedId[..16] : normalizedId;
    }

    private static string NormalizeAlphaNumeric(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : Regex.Replace(value, @"[^0-9A-Za-z]", string.Empty).ToUpperInvariant();

    private async Task<Tenant?> ResolveTenantAsync(string tenantId, CancellationToken cancellationToken)
    {
        return await _context.Tenants.FirstOrDefaultAsync(
            t => tenantId != "" && tenantId != "DEFAULT"
                && (t.Id == tenantId || t.Subdomain == tenantId || t.Code == tenantId),
            cancellationToken);
    }
}

