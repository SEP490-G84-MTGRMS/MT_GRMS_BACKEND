namespace MT_GRMS.Domain.Constants;

public static class SystemRoles
{
    public const string Admin = "ADMIN";
    public const string StoreOwner = "STORE_OWNER";
    public const string Staff = "STAFF";
    public const string Employee = "EMPLOYEE";

    /// <summary>
    /// Quyền dành cho tất cả người dùng phân hệ Nhân sự (chỉ gồm Chủ cửa hàng và Nhân viên STAFF, không bao gồm ADMIN SaaS)
    /// </summary>
    public const string HrAllStaffAndOwner = "STORE_OWNER,STAFF";

    /// <summary>
    /// Quyền dành cho Quản trị viên và Chủ cửa hàng
    /// </summary>
    public const string OwnerOrAdmin = "STORE_OWNER,ADMIN";

    /// <summary>
    /// Quyền dành cho Chủ cửa hàng và Quản trị viên hệ thống (hỗ trợ cả PascalCase từ token cũ)
    /// </summary>
    public const string StoreOwnerOrAdmin = "StoreOwner,STORE_OWNER,Admin,ADMIN";

    /// <summary>
    /// Quyền dành cho tất cả người dùng hệ thống (Chủ cửa hàng, Quản trị viên và Nhân viên STAFF)
    /// </summary>
    public const string AllStaffAndOwner = "STORE_OWNER,ADMIN,STAFF";
}

