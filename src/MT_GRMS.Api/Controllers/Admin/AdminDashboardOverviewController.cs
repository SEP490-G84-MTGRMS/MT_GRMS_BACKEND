using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Infrastructure.Persistence;

namespace MT_GRMS.Api.Controllers;

[ApiController]
[Route("api/admin/dashboard/overview")]
[Authorize(Roles = SystemRoles.Admin)]
public class AdminDashboardOverviewController(AppDbContext context) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(
        string period = "thisMonth",
        CancellationToken cancellationToken = default)
    {
        // 1. Xác định khoảng thời gian theo giờ Việt Nam (UTC+7)
        var vnNow = DateTime.UtcNow.AddHours(7);

        DateTime startLocal;
        DateTime endLocalExclusive;

        if (period == "today")
        {
            startLocal = vnNow.Date;
            endLocalExclusive = vnNow.Date.AddDays(1);
        }
        else if (period == "thisMonth")
        {
            startLocal = new DateTime(vnNow.Year, vnNow.Month, 1);
            endLocalExclusive = startLocal.AddMonths(1);
        }
        else if (period == "thisYear")
        {
            startLocal = new DateTime(vnNow.Year, 1, 1);
            endLocalExclusive = new DateTime(vnNow.Year + 1, 1, 1);
        }
        else
        {
            return BadRequest(new { success = false, message = "Khoảng thời gian không hợp lệ." });
        }

        // 2. Lấy danh sách tenant để đếm tổng số cửa hàng và cơ cấu gói
        var tenants = await context.Tenants
            .AsNoTracking()
            .Where(t => !t.IsDeleted)
            .Select(t => new { t.Id, t.CurrentPlan })
            .ToListAsync(cancellationToken);

        var activeTenantIds = new HashSet<string>();
        var tenantCountByPlan = new Dictionary<string, int>();
        var totalTenantsWithPlan = 0;

        foreach (var tenant in tenants)
        {
            activeTenantIds.Add(tenant.Id);

            if (!string.IsNullOrWhiteSpace(tenant.CurrentPlan))
            {
                totalTenantsWithPlan++;
                if (tenantCountByPlan.ContainsKey(tenant.CurrentPlan))
                {
                    tenantCountByPlan[tenant.CurrentPlan]++;
                }
                else
                {
                    tenantCountByPlan[tenant.CurrentPlan] = 1;
                }
            }
        }

        var dbPlans = await context.SubscriptionPlans
            .AsNoTracking()
            .Where(p => !p.IsDeleted)
            .OrderBy(p => p.PriceMonthly)
            .ToListAsync(cancellationToken);

        var plans = new List<object>();
        foreach (var p in dbPlans)
        {
            var count = 0;
            if (tenantCountByPlan.TryGetValue(p.PlanCode, out var byCode))
            {
                count = byCode;
            }
            else if (tenantCountByPlan.TryGetValue(p.Id, out var byId))
            {
                count = byId;
            }

            double percentage = 0;
            if (totalTenantsWithPlan > 0)
            {
                percentage = Math.Round((double)count / totalTenantsWithPlan * 100, 1);
            }

            plans.Add(new
            {
                id = p.Id,
                planName = p.PlanName,
                subtitle = $"Tối đa {p.MaxBranches} CN, {p.MaxStaff} NV",
                tenantCount = count,
                percentage
            });
        }

        // 3. Lấy giao dịch trả phí thành công trong kỳ (mua gói, nâng cấp, mua thêm - không gồm nạp ví)
        var startUtc = DateTime.SpecifyKind(startLocal.AddHours(-7), DateTimeKind.Utc);
        var endUtc = DateTime.SpecifyKind(endLocalExclusive.AddHours(-7), DateTimeKind.Utc);

        var rawTransactions = await context.WalletTransactions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(t =>
                !t.IsDeleted &&
                t.Status == "SUCCESS" &&
                (t.Type == "PURCHASE_PLAN" || t.Type == "UPGRADE_PLAN" || t.Type == "PURCHASE_ADDON") &&
                t.CreatedAt >= startUtc &&
                t.CreatedAt < endUtc)
            .Select(t => new { t.TenantId, t.CreatedAt, t.Amount })
            .ToListAsync(cancellationToken);

        // 4. Tính tổng doanh thu và chia cột biểu đồ theo giờ / ngày / tháng
        decimal totalRevenue = 0;
        var purchaseCount = 0;
        var points = new List<object>();

        if (period == "today")
        {
            var hourly = new decimal[24];
            foreach (var tx in rawTransactions)
            {
                if (!activeTenantIds.Contains(tx.TenantId)) continue;
                totalRevenue += tx.Amount;
                purchaseCount++;
                var hour = tx.CreatedAt.AddHours(7).Hour;
                hourly[hour] += tx.Amount;
            }

            for (var h = 0; h < 24; h++)
            {
                points.Add(new { date = $"{h:00}:00", amount = hourly[h] });
            }
        }
        else if (period == "thisYear")
        {
            var monthly = new decimal[13];
            foreach (var tx in rawTransactions)
            {
                if (!activeTenantIds.Contains(tx.TenantId)) continue;
                totalRevenue += tx.Amount;
                purchaseCount++;
                var month = tx.CreatedAt.AddHours(7).Month;
                monthly[month] += tx.Amount;
            }

            for (var m = 1; m <= 12; m++)
            {
                points.Add(new { date = $"{vnNow.Year}-{m:00}", amount = monthly[m] });
            }
        }
        else
        {
            var daily = new Dictionary<DateTime, decimal>();
            foreach (var tx in rawTransactions)
            {
                if (!activeTenantIds.Contains(tx.TenantId)) continue;
                totalRevenue += tx.Amount;
                purchaseCount++;
                var day = tx.CreatedAt.AddHours(7).Date;
                if (daily.ContainsKey(day))
                {
                    daily[day] += tx.Amount;
                }
                else
                {
                    daily[day] = tx.Amount;
                }
            }

            for (var day = startLocal.Date; day <= vnNow.Date; day = day.AddDays(1))
            {
                decimal amount = 0;
                if (daily.TryGetValue(day, out var val))
                {
                    amount = val;
                }
                points.Add(new { date = day.ToString("yyyy-MM-dd"), amount });
            }
        }

        return Ok(new
        {
            success = true,
            data = new
            {
                totalTenants = tenants.Count,
                purchaseAmount = totalRevenue,
                purchaseCount,
                points,
                plans
            }
        });
    }
}
