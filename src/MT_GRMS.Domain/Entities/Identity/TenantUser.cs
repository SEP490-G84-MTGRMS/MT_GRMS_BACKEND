using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Identity;

/// <summary>
/// Bảng TenantUsers (Phân quyền Tenant - Composite Key TenantID + UserID)
/// </summary>
public class TenantUser
{
    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string UserId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string Role { get; set; } = UserRoleNames.Staff;

    public bool IsActive { get; set; } = true;
    public DateTime AssignedAt { get; set; } = DateTime.UtcNow;

    [NotMapped]
    public UserRole UserRole
    {
        get => UserRoleNames.FromString(Role);
        set => Role = value.ToStringRole();
    }

    // Navigations
    [ForeignKey(nameof(TenantId))]
    public Tenant? Tenant { get; set; }

    [ForeignKey(nameof(UserId))]
    public User? User { get; set; }
}
