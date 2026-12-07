namespace MT_GRMS.Domain.Common;

/// <summary>
/// Hợp đồng dấu thời gian tạo/cập nhật tự động trong AppDbContext.
/// </summary>
public interface IAuditableEntity
{
    DateTime CreatedAt { get; set; }
    DateTime? UpdatedAt { get; set; }
}

/// <summary>
/// Hợp đồng xóa mềm (Soft Delete).
/// </summary>
public interface ISoftDeletable
{
    bool IsDeleted { get; set; }
}

/// <summary>
/// Hợp đồng thực thể thuộc phạm vi một Tenant (Multi-Tenant):
/// tự động áp dụng Global Query Filter (!IsDeleted && TenantId == CurrentTenantId),
/// chống IDOR khi ghi và dùng được với GenericRepository&lt;T&gt;.
/// </summary>
public interface ITenantEntity : IAuditableEntity, ISoftDeletable
{
    Guid Id { get; set; }
    string TenantId { get; set; }
    Guid? CreatedBy { get; set; }
}
