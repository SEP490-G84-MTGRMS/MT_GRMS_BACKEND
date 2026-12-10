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

        // Trường hợp 1: Mã nạp cố định theo gian hàng (FIXED-<unixTimestamp>)
        if (orderCode.StartsWith("FIXED-", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(orderCode[6..], out var sinceUnix))
        {
            var sinceUtc = DateTimeOffset.FromUnixTimeSeconds(sinceUnix).UtcDateTime;
            var latestSuccess = await _context.WalletTransactions.AsNoTracking()
                .Where(t => t.TenantId == tenant.Id
                    && t.Type == "TOPUP"
                    && t.Status == "SUCCESS"
                    && (t.CompletedAt ?? t.CreatedAt) >= sinceUtc)
                .OrderByDescending(t => t.CompletedAt ?? t.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);

            if (latestSuccess != null)
            {
                return new TopupOrderStatusResponse(
                    OrderCode: orderCode,
                    Status: "COMPLETED",
                    Amount: latestSuccess.Amount,
                    NewBalance: tenant.WalletBalance,
                    CompletedAt: latestSuccess.CompletedAt
                );
            }

            return new TopupOrderStatusResponse(
                OrderCode: orderCode,
                Status: "PENDING",
                Amount: 0,
                NewBalance: tenant.WalletBalance,
                CompletedAt: null
            );
        }

        // Trường hợp 2: Đơn nạp cũ theo OrderCode lưu trong bảng WalletTransactions
        var order = await _context.WalletTransactions.AsNoTracking()
            .SingleOrDefaultAsync(t => t.TenantId == tenant.Id
                && t.Type == "TOPUP"
                && t.OrderCode != null
                && t.OrderCode == orderCode, cancellationToken);
        if (order == null)
        {
            return null;
        }

        string status;
        decimal amount;
        if (order.Status == "SUCCESS")
        {
            status = "COMPLETED";
            amount = order.Amount;
        }
        else if (order.Status == "PENDING" && order.ExpiresAt <= DateTime.UtcNow)
        {
            status = "EXPIRED";
            amount = order.RequestedAmount ?? order.Amount;
        }
        else
        {
            status = order.Status;
            amount = order.RequestedAmount ?? order.Amount;
        }

        return new TopupOrderStatusResponse(
            OrderCode: order.OrderCode!,
            Status: status,
            Amount: amount,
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

        // Kiểm tra đúng số tài khoản nhận tiền nạp ví của hệ thống (nếu webhook có gửi kèm)
        if (!string.IsNullOrWhiteSpace(_sepaySettings.AccountNumber)
            && !string.IsNullOrWhiteSpace(payload.AccountNumber))
        {
            var expectedAccount = NormalizeAlphaNumeric(_sepaySettings.AccountNumber);
            var actualAccount = NormalizeAlphaNumeric(payload.AccountNumber);
            if (!string.Equals(expectedAccount, actualAccount, StringComparison.OrdinalIgnoreCase))
            {
                return new SepayWebhookResult(false, "Số tài khoản nhận tiền không khớp với cấu hình hệ thống.", null, null, 0);
            }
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
        string reference;
        if (string.IsNullOrWhiteSpace(payload.ReferenceCode))
        {
            reference = $"SEPAY-{payload.Id}";
        }
        else
        {
            reference = payload.ReferenceCode.Trim();
        }

        // 1. Chống cộng trùng giao dịch (Idempotent)
        var existing = await _context.WalletTransactions.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.Type == "TOPUP"
                && (t.Status == "SUCCESS" || t.Status == "REVIEW")
                && (t.ReferenceCode == reference || (sepayId != null && t.SepayTransactionId == sepayId)),
                cancellationToken);
        if (existing != null)
        {
            return new SepayWebhookResult(true, "Giao dịch đã được xử lý trước đó (Idempotent)",
                existing.OrderCode ?? existing.ReconciliationOrderCode, existing.TenantId, existing.Amount);
        }

        // 2. Xác định gian hàng (và đơn nạp cũ nếu có) từ nội dung chuyển khoản
        var (tenant, order, unmatchedCode) = await ResolveTransferTargetAsync(payload.Content, cancellationToken);
        if (tenant == null)
        {
            return new SepayWebhookResult(false, "Không xác định được gian hàng từ nội dung chuyển khoản.",
                unmatchedCode, null, payload.TransferAmount);
        }

        var metadataJson = JsonSerializer.Serialize(new
        {
            payload.Gateway,
            payload.AccountNumber,
            payload.TransactionDate,
            payload.Content,
            payload.TransferAmount
        });

        // 3. Nếu đơn nạp cũ đã hoàn tất/hủy mà khách vẫn chuyển thêm -> lưu REVIEW chờ đối soát, không cộng ví
        var isAlreadyProcessedOrder = order != null && order.Status != "PENDING" && order.Status != "EXPIRED";
        if (isAlreadyProcessedOrder)
        {
            var reviewTx = new WalletTransaction
            {
                TenantId = tenant.Id,
                TransactionCode = $"WAL-{Guid.NewGuid():N}",
                Type = "TOPUP",
                ReconciliationOrderCode = order!.OrderCode,
                Amount = payload.TransferAmount,
                BalanceBefore = tenant.WalletBalance,
                BalanceAfter = tenant.WalletBalance,
                Status = "REVIEW",
                Description = "Khoản nạp dùng mã đơn đã hoàn tất hoặc đã hủy, chờ đối soát",
                PaymentMethod = "VietQR",
                ReferenceCode = reference,
                SepayTransactionId = sepayId,
                Metadata = metadataJson
            };
            _context.WalletTransactions.Add(reviewTx);
            await _context.SaveChangesAsync(cancellationToken);

            return new SepayWebhookResult(true, "Đã lưu khoản chuyển chờ đối soát.",
                order.OrderCode, tenant.Id, payload.TransferAmount);
        }

        // 4. Cộng tiền vào ví và ghi sổ cái giao dịch
        WalletTransaction walletTx;
        if (order != null)
        {
            walletTx = order;
        }
        else
        {
            walletTx = new WalletTransaction
            {
                TenantId = tenant.Id,
                TransactionCode = $"WAL-{Guid.NewGuid():N}",
                Type = "TOPUP"
            };
            _context.WalletTransactions.Add(walletTx);
        }

        var balanceBefore = tenant.WalletBalance;
        tenant.WalletBalance += payload.TransferAmount;

        walletTx.Amount = payload.TransferAmount;
        walletTx.BalanceBefore = balanceBefore;
        walletTx.BalanceAfter = tenant.WalletBalance;
        walletTx.CompletedAt = DateTime.UtcNow;
        walletTx.Status = "SUCCESS";
        walletTx.Description = "Nạp tiền ví gian hàng qua VietQR SePay";
        walletTx.PaymentMethod = "VietQR";
        walletTx.ReferenceCode = reference;
        walletTx.SepayTransactionId = sepayId;
        walletTx.Metadata = metadataJson;

        await _context.SaveChangesAsync(cancellationToken);
        return new SepayWebhookResult(true, "Đã cộng tiền vào ví.",
            order?.OrderCode, tenant.Id, payload.TransferAmount);
    }

    private async Task<(Tenant? Tenant, WalletTransaction? Order, string MatchedCode)> ResolveTransferTargetAsync(
        string? content,
        CancellationToken cancellationToken)
    {
        var text = content ?? string.Empty;
        var walMatch = Regex.Match(text, @"\bWAL[\s\-_]*([0-9A-Za-z][0-9A-Za-z\-_]*)", RegexOptions.IgnoreCase);
        if (!walMatch.Success)
        {
            return (null, null, string.Empty);
        }

        var rawCode = walMatch.Groups[1].Value.ToUpperInvariant();
        var normalizedCode = NormalizeAlphaNumeric(rawCode);
        var fallbackCode = string.IsNullOrEmpty(normalizedCode) ? rawCode : normalizedCode;

        // Cách 1: Khớp mã nạp cố định theo Tenant.Code (hoặc Tenant.Id nếu Code rỗng)
        if (!string.IsNullOrEmpty(normalizedCode))
        {
            var tenantByCode = await _context.Tenants.SingleOrDefaultAsync(
                t => t.Code != "" && (t.Code.ToUpper() == rawCode
                    || t.Code.Replace("-", "").Replace("_", "").ToUpper() == normalizedCode),
                cancellationToken);
            if (tenantByCode != null)
            {
                return (tenantByCode, null, fallbackCode);
            }

            var emptyCodeTenants = await _context.Tenants
                .Where(t => t.Code == "")
                .ToListAsync(cancellationToken);
            var tenantById = emptyCodeTenants.SingleOrDefault(t => GetTenantTopupCode(t) == normalizedCode);
            if (tenantById != null)
            {
                return (tenantById, null, fallbackCode);
            }
        }

        // Cách 2: Khớp đơn nạp cũ theo OrderCode / TransferContent (tương thích ngược)
        if (!string.IsNullOrEmpty(rawCode))
        {
            var transferContent = $"WAL {rawCode}";
            var order = await _context.WalletTransactions
                .SingleOrDefaultAsync(t => t.Type == "TOPUP" && t.OrderCode != null
                    && (t.OrderCode == rawCode || t.OrderCode == normalizedCode || t.TransferContent == transferContent),
                    cancellationToken);
            if (order != null)
            {
                var orderTenant = await _context.Tenants.FindAsync(new object[] { order.TenantId }, cancellationToken);
                return (orderTenant, order, fallbackCode);
            }
        }

        // Cách 3: Dự phòng khi ngân hàng đổi dấu '-' thành khoảng trắng (VD: "WAL MD RETAIL 01")
        var afterWal = text[(walMatch.Index + 3)..];
        var compactAfterWal = NormalizeAlphaNumeric(afterWal);
        if (compactAfterWal.Length >= 4)
        {
            var allTenants = await _context.Tenants.ToListAsync(cancellationToken);
            var candidates = allTenants
                .Select(t => (Tenant: t, TopupCode: GetTenantTopupCode(t)))
                .Where(x => x.TopupCode.Length >= 4 && compactAfterWal.StartsWith(x.TopupCode, StringComparison.Ordinal))
                .OrderByDescending(x => x.TopupCode.Length)
                .ToList();

            if (candidates.Count == 1)
            {
                return (candidates[0].Tenant, null, fallbackCode);
            }
            if (candidates.Count > 1 && candidates[0].TopupCode.Length > candidates[1].TopupCode.Length)
            {
                return (candidates[0].Tenant, null, fallbackCode);
            }
        }

        return (null, null, fallbackCode);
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

