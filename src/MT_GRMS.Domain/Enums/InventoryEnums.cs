namespace MT_GRMS.Domain.Enums;

/// <summary>
/// Flat lifecycle states for inter-branch inventory transfers (FE-15):
/// - Pending: Created by Store Owner and waiting for source branch dispatch.
/// - InTransit: Source branch stock deducted under FOR UPDATE; goods are in transit.
/// - Completed: Destination branch received goods (with or without discrepancy) and updated WAC.
/// - Cancelled: Cancelled before dispatch (from Pending); no stock mutation occurred.
/// - Returned: Returned to source branch while InTransit; source branch stock restored.
/// </summary>
public enum TransferStatus
{
    Pending = 1,
    InTransit = 2,
    Completed = 3,
    Cancelled = 4,
    Returned = 5
}
