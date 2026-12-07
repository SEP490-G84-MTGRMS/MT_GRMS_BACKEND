using System.ComponentModel.DataAnnotations;
using MT_GRMS.Domain.Common;

namespace MT_GRMS.Domain.Entities.SaaS;

/// <summary>
/// Bảng SubscriptionPlans (Gói dịch vụ SaaS cấp hệ thống)
/// </summary>
public class SubscriptionPlan : IAuditableEntity, ISoftDeletable
{
    [Key, MaxLength(50)]
    public string Id { get; set; } = Uuid7.NewString();

    [Required, MaxLength(50)]
    public string PlanCode { get; set; } = string.Empty;

    [Required, MaxLength(150)]
    public string PlanName { get; set; } = string.Empty;

    public decimal PriceMonthly { get; set; }
    public decimal PriceYearly { get; set; }
    public int MaxBranches { get; set; } = 1;
    public int MaxStaff { get; set; } = 5;
    public string? EnabledModulesJson { get; set; }
    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Navigation
    public ICollection<Tenant> Tenants { get; set; } = new List<Tenant>();
}
