using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Domain.Entities.Supplier;

public class Supplier : ITenantEntity
{
    [Key]
    public Guid Id { get; set; } = Uuid7.NewGuid();

    [Required, MaxLength(50)]
    public string TenantId { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string Code { get; set; } = string.Empty;

    [Required, MaxLength(255)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(255)]
    public string? TradeName { get; set; }

    public SupplierType SupplierType { get; set; } = SupplierType.Goods;

    [Required, MaxLength(150)]
    public string ContactPerson { get; set; } = string.Empty;

    [Required, MaxLength(30)]
    public string Phone { get; set; } = string.Empty;

    [NotMapped]
    public string? ContactPhone { get; set; }

    [MaxLength(150)]
    public string? Email { get; set; }

    [MaxLength(500)]
    public string? Address { get; set; }

    [NotMapped]
    public string? Ward { get; set; }
    [NotMapped]
    public string? District { get; set; }
    [NotMapped]
    public string? Province { get; set; }

    public int PaymentTermDays { get; set; } = 0;
    public decimal CreditLimit { get; set; } = 0;
    public decimal CurrentDebt { get; set; } = 0;
    public decimal OverdueDebt { get; set; } = 0;
    public decimal Rating { get; set; } = 5.0m;
    public SupplierStatus Status { get; set; } = SupplierStatus.Active;

    [MaxLength(64)]
    public string? LinkedCustomerId { get; set; }

    [MaxLength(50)]
    public string? TaxCode { get; set; }

    [MaxLength(255)]
    public string? CompanyName { get; set; }

    [MaxLength(500)]
    public string? InvoiceAddress { get; set; }

    [MaxLength(100)]
    public string? BankName { get; set; }

    [MaxLength(50)]
    public string? BankAccount { get; set; }

    [NotMapped]
    public string? BankAccountNumber { get => BankAccount; set => BankAccount = value; }

    [MaxLength(150)]
    public string? AccountHolder { get; set; }

    [NotMapped]
    public string? BankAccountHolder { get => AccountHolder; set => AccountHolder = value; }

    [MaxLength(1000)]
    public string? Note { get; set; }

    [NotMapped]
    public string? Notes { get => Note; set => Note = value; }

    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;

    public ICollection<SupplierDebtHistory> DebtHistories { get; set; } = new List<SupplierDebtHistory>();
}
