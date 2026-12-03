using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Identity;

/// <summary>
/// Bảng Users (Tài khoản người dùng toàn hệ thống và mã PIN bảo mật PBKDF2)
/// </summary>
public class User : IAuditableEntity, ISoftDeletable
{
    [Key, MaxLength(50)]
    public string Id { get; set; } = Uuid7.NewString();

    [Required, MaxLength(100)]
    public string UserName { get; set; } = string.Empty;

    [Required, MaxLength(500)]
    public string PasswordHash { get; set; } = string.Empty;

    [Required, MaxLength(150)]
    public string FullName { get; set; } = string.Empty;

    [Required, MaxLength(150)]
    public string Email { get; set; } = string.Empty;

    [MaxLength(30)]
    public string? Phone { get; set; }

    [MaxLength(500)]
    public string? AvatarUrl { get; set; }

    public bool IsActive { get; set; } = true;
    public bool IsAdmin { get; set; } = false;
    public bool IsEmailVerified { get; set; } = false;
    public bool IsTwoFactorEnabled { get; set; } = false;

    [Required, MaxLength(150)]
    public string NormalizedEmail { get; set; } = string.Empty;

    [MaxLength(30)]
    public string? NormalizedPhone { get; set; }

    public DateTime? TrialConsumedAt { get; set; }
    public bool MustChangePassword { get; set; } = false;
    public DateTime? LastLoginAt { get; set; }

    [MaxLength(100)]
    public string? LastLoginIp { get; set; }

    [MaxLength(100)]
    public string? SecurityStamp { get; set; }

    [MaxLength(20)]
    public string? PasswordResetOtp { get; set; }

    public DateTime? OtpExpiry { get; set; }

    [MaxLength(500)]
    public string? RefreshToken { get; set; }

    public DateTime? RefreshTokenExpiryTime { get; set; }
    public int AccessFailedCount { get; set; } = 0;
    public DateTime? LockoutEnd { get; set; }

    // Security PIN (PBKDF2 >= 600.000 iterations)
    [MaxLength(500)]
    public string? SecurityPinHash { get; set; }

    [MaxLength(200)]
    public string? SecurityPinSalt { get; set; }

    public int FailedPinAttempts { get; set; } = 0;
    public DateTime? PinLockedUntilUtc { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    // Backward compatibility aliases
    [NotMapped]
    public string Username { get => UserName; set => UserName = value; }
    [NotMapped]
    public string Password { get => PasswordHash; set => PasswordHash = value; }

    // Vai trò người dùng (Enum UserRole: Admin, StoreOwner, Staff)
    [NotMapped]
    public string Role
    {
        get => IsAdmin ? UserRoleNames.Admin : (TenantUsers.FirstOrDefault()?.Role ?? UserRoleNames.StoreOwner);
        set
        {
            if (value?.Equals(UserRoleNames.Admin, StringComparison.OrdinalIgnoreCase) == true)
            {
                IsAdmin = true;
            }
            var tu = TenantUsers.FirstOrDefault();
            if (tu != null)
            {
                tu.Role = value ?? UserRoleNames.Staff;
            }
        }
    }

    [NotMapped]
    public UserRole UserRole => UserRoleNames.FromString(Role);

    // Navigations
    public ICollection<TenantUser> TenantUsers { get; set; } = new List<TenantUser>();
}

public class Role : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string RoleName { get; set; } = string.Empty;

    [MaxLength(500)]
    public string Description { get; set; } = string.Empty;

    public string PermissionsJson { get; set; } = "[]";

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
}
