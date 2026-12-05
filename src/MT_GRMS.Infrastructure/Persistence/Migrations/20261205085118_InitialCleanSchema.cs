using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MT_GRMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCleanSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BusinessDayClosings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    BusinessDate = table.Column<DateOnly>(type: "date", nullable: false),
                    BusinessDayStartTime = table.Column<TimeSpan>(type: "interval", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    SupersedesClosingId = table.Column<Guid>(type: "uuid", nullable: true),
                    PreviewToken = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    TotalShifts = table.Column<int>(type: "integer", nullable: false),
                    TotalOrders = table.Column<int>(type: "integer", nullable: false),
                    TotalCashSales = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalBankSales = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    OwnerShiftlessCashSales = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    OwnerShiftlessBankSales = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalCashIn = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalCashOut = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalRetainedFloat = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalDroppedToSafe = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalDiscrepancy = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    ClosedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ReopenedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ReopenedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReopenReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ReferenceCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BusinessDayClosings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BusinessDayClosings_BusinessDayClosings_SupersedesClosingId",
                        column: x => x.SupersedesClosingId,
                        principalTable: "BusinessDayClosings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CashbookEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    EntryCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountType = table.Column<int>(type: "integer", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: true),
                    EntryType = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    BalanceAfter = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    SourceType = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    CategoryCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    FinancialNature = table.Column<int>(type: "integer", nullable: false),
                    TaxTreatment = table.Column<int>(type: "integer", nullable: false),
                    TaxTreatmentReason = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReferenceCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ReversedEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                    AuditHash = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    AuditSchemaVersion = table.Column<int>(type: "integer", nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashbookEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Categories",
                columns: table => new
                {
                    CategoryID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    CategoryCode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Categories", x => x.CategoryID);
                });

            migrationBuilder.CreateTable(
                name: "Customers",
                columns: table => new
                {
                    CustomerID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    CustomerCode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Email = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Address = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    MembershipTier = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "Standard"),
                    RewardPoints = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    TotalSpending = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    TotalDebt = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    LastDebtIncurredAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LastRepaymentAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    Notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Customers", x => x.CustomerID);
                });

            migrationBuilder.CreateTable(
                name: "FinanceAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: true),
                    PaymentAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    AccountType = table.Column<int>(type: "integer", nullable: false),
                    AccountName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    CurrentBalance = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    BankName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    AccountNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    AccountHolderName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    BankCode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false, defaultValue: "VND"),
                    IsDefaultForVietQr = table.Column<bool>(type: "boolean", nullable: false),
                    SepayApiKeyEncrypted = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    SepayWebhookSecret = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SepayConnectionStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "NotConfigured"),
                    SepayLastVerifiedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SepayLastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ActiveShiftId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "bytea", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FinanceAccounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "HouseholdTaxSnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: true),
                    PeriodType = table.Column<int>(type: "integer", nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    PeriodNumber = table.Column<int>(type: "integer", nullable: false),
                    AnnualAccumulatedRevenue = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    HouseholdGroup = table.Column<int>(type: "integer", nullable: false),
                    IsTaxExempt = table.Column<bool>(type: "boolean", nullable: false),
                    TaxableRevenueInPeriod = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    VatRate = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    VatAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    PitRate = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    PitAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalTaxAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    AppliedPitMethod = table.Column<int>(type: "integer", nullable: true),
                    BookDataJson = table.Column<string>(type: "text", nullable: false),
                    TaxPolicyJson = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    AuditSignature = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    FinalizedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    FinalizedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    Notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    RevisionNumber = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    SupersededSnapshotId = table.Column<Guid>(type: "uuid", nullable: true),
                    RectificationReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HouseholdTaxSnapshots", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IdempotencyRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Endpoint = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    PayloadHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ResponseJson = table.Column<string>(type: "text", nullable: false),
                    StatusCode = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "PENDING"),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IdempotencyRecords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LoyaltySettings",
                columns: table => new
                {
                    LoyaltySettingID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    EarningRateAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 10000.00m),
                    EarningPoints = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    RedemptionRatePoints = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    RedemptionRateAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 1000.00m),
                    MinRedemptionPoints = table.Column<int>(type: "integer", nullable: false, defaultValue: 20),
                    PointsExpiryMonths = table.Column<int>(type: "integer", nullable: false, defaultValue: 12),
                    MaxRedemptionPercent = table.Column<int>(type: "integer", nullable: false, defaultValue: 50),
                    AllowPointsWithPromotions = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LoyaltySettings", x => x.LoyaltySettingID);
                });

            migrationBuilder.CreateTable(
                name: "Notifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    RecipientUserId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ActionUrl = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    IsRead = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    ReadAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Notifications", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PayloadJson = table.Column<string>(type: "text", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ProcessedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LockedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    LastError = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboxMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PlatformSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TrialDays = table.Column<int>(type: "integer", nullable: false, defaultValue: 3),
                    GracePeriodDays = table.Column<int>(type: "integer", nullable: false, defaultValue: 7),
                    BranchAddonPriceMonthly = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 80000m),
                    StorageAddonPricePerGbMonthly = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 15000m),
                    MasterBankCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, defaultValue: "MBBank"),
                    MasterBankName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, defaultValue: "MB Bank (Ngân hàng Quân Đội)"),
                    MasterAccountNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, defaultValue: "190065228888"),
                    MasterAccountName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, defaultValue: "CONG TY TNHH PHAN MEM MT-GRMS"),
                    SupportHotline = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, defaultValue: "1900 6522"),
                    SupportEmail = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, defaultValue: "support@thviet.vn"),
                    SupportZalo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, defaultValue: "0912345678"),
                    IsMaintenanceMode = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    MaintenanceMessage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    MaintenanceExpectedEndTime = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Promotions",
                columns: table => new
                {
                    PromotionID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    PromotionCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    PromotionName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    DiscountValue = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    MinOrderValue = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    MaxDiscountAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    UsageLimit = table.Column<int>(type: "integer", nullable: true),
                    UsedCount = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    StartDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    EndDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    Description = table.Column<string>(type: "text", maxLength: 1000, nullable: true),
                    TargetBranches = table.Column<string>(type: "text", maxLength: 500, nullable: false, defaultValue: "ALL"),
                    BudgetLimit = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    TotalDiscountGiven = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    VoucherPrefix = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    TotalVoucherQuantity = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Promotions", x => x.PromotionID);
                });

            migrationBuilder.CreateTable(
                name: "SubscriptionPlans",
                columns: table => new
                {
                    PlanID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    PlanCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    PlanName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PriceMonthly = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    PriceYearly = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    MaxBranches = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    MaxStaff = table.Column<int>(type: "integer", nullable: false, defaultValue: 5),
                    EnabledModulesJson = table.Column<string>(type: "text", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubscriptionPlans", x => x.PlanID);
                    table.UniqueConstraint("AK_SubscriptionPlans_PlanCode", x => x.PlanCode);
                });

            migrationBuilder.CreateTable(
                name: "TransferRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    RequestCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ToBranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "Open"),
                    Priority = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "Urgent"),
                    RelatedOrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    RequiredAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CancelledAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CancelReason = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransferRequests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Users",
                columns: table => new
                {
                    UserID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    UserName = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    PasswordHash = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    FullName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Email = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    AvatarUrl = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    IsAdmin = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    IsEmailVerified = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    IsTwoFactorEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    NormalizedEmail = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedPhone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    TrialConsumedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LastLoginAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SecurityStamp = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PasswordResetOtp = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    RefreshToken = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    RefreshTokenExpiryTime = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Users", x => x.UserID);
                });

            migrationBuilder.CreateTable(
                name: "LoyaltyPointAdjustments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    PointsChanged = table.Column<int>(type: "integer", nullable: false),
                    BalanceAfter = table.Column<int>(type: "integer", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    PerformedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LoyaltyPointAdjustments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LoyaltyPointAdjustments_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "CustomerID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentTransactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: true),
                    PaymentAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    FinanceAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    BankTransactionId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Gateway = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    AmountIn = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Accumulated = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    TransactionContent = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ReferenceNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    TransactionDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    VerifiedBySepayApi = table.Column<bool>(type: "boolean", nullable: false),
                    RawPayloadJson = table.Column<string>(type: "text", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentTransactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PaymentTransactions_FinanceAccounts_FinanceAccountId",
                        column: x => x.FinanceAccountId,
                        principalTable: "FinanceAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExpenseVouchers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    VoucherCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: true),
                    BeneficiaryName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Nature = table.Column<int>(type: "integer", nullable: false),
                    ReferenceCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    RefundedAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m),
                    IsSettled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    PaymentSourceType = table.Column<int>(type: "integer", nullable: false),
                    PaymentSourceAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    HouseholdTaxSnapshotId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsTaxDeductible = table.Column<bool>(type: "boolean", nullable: false),
                    InvoiceNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SellerTaxCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    EvidenceAttachmentUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsFlaggedAsSuspiciousSplit = table.Column<bool>(type: "boolean", nullable: false),
                    SuspiciousReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ApprovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    PaidAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ExpenseDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseVouchers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseVouchers_HouseholdTaxSnapshots_HouseholdTaxSnapshotId",
                        column: x => x.HouseholdTaxSnapshotId,
                        principalTable: "HouseholdTaxSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TaxFilingConfirmations",
                columns: table => new
                {
                    SnapshotId = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ConfirmedBy = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ConfirmedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TaxFilingConfirmations", x => x.SnapshotId);
                    table.ForeignKey(
                        name: "FK_TaxFilingConfirmations_HouseholdTaxSnapshots_SnapshotId",
                        column: x => x.SnapshotId,
                        principalTable: "HouseholdTaxSnapshots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "VoucherCodes",
                columns: table => new
                {
                    VoucherCodeID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    PromotionID = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "UNUSED"),
                    CustomerID = table.Column<Guid>(type: "uuid", nullable: true),
                    CustomerName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CustomerPhone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    OrderID = table.Column<Guid>(type: "uuid", nullable: true),
                    OrderCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    UsedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VoucherCodes", x => x.VoucherCodeID);
                    table.ForeignKey(
                        name: "FK_VoucherCodes_Promotions_PromotionID",
                        column: x => x.PromotionID,
                        principalTable: "Promotions",
                        principalColumn: "PromotionID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Tenants",
                columns: table => new
                {
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Subdomain = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    TaxCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Hotline = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Address = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    City = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "ACTIVE"),
                    SubscriptionStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "NO_PLAN"),
                    WalletBalance = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false, defaultValue: 0m),
                    CurrentPlan = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ExtraBranches = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    ExtraStorageGb = table.Column<int>(type: "integer", nullable: false),
                    StorageAddonExpiresAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    StorageUsedBytes = table.Column<long>(type: "bigint", nullable: false),
                    HasStaffManagementAddon = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    SubscriptionExpiresAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    TrialStartedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    TrialExpiresAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    FirstPaidAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    GracePeriodExpiresAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LockType = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    LockReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    LockedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    LockedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SepayApiKeyEncrypted = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    SepayWebhookSecret = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    IsSepayEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    CashOutApprovalThreshold = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    CashOutShiftTotalLimit = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tenants", x => x.TenantID);
                    table.ForeignKey(
                        name: "FK_Tenants_SubscriptionPlans_CurrentPlan",
                        column: x => x.CurrentPlan,
                        principalTable: "SubscriptionPlans",
                        principalColumn: "PlanCode",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "TransferRequestDetails",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    TransferRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedQuantity = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    AllocatedQuantity = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    ReceivedQuantity = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                    Unit = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransferRequestDetails", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TransferRequestDetails_TransferRequests_TransferRequestId",
                        column: x => x.TransferRequestId,
                        principalTable: "TransferRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AuditLogs",
                columns: table => new
                {
                    LogID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ActorID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ActorName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ActorRole = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ActionType = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    TargetEntity = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    TargetID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    OldValuesJson = table.Column<string>(type: "text", nullable: true),
                    NewValuesJson = table.Column<string>(type: "text", nullable: true),
                    IpAddress = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                    UserAgent = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditLogs", x => x.LogID);
                    table.ForeignKey(
                        name: "FK_AuditLogs_Tenants_TenantID",
                        column: x => x.TenantID,
                        principalTable: "Tenants",
                        principalColumn: "TenantID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AuditLogs_Users_ActorID",
                        column: x => x.ActorID,
                        principalTable: "Users",
                        principalColumn: "UserID",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "Branches",
                columns: table => new
                {
                    BranchID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BranchCode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Address = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    Phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Email = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    ManagerName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    IsHeadquarter = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    CurrentBankFinanceAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    BusinessDayStartTime = table.Column<TimeSpan>(type: "interval", nullable: false, defaultValue: new TimeSpan(0, 6, 0, 0, 0)),
                    StandardDayHours = table.Column<decimal>(type: "numeric(4,2)", nullable: false, defaultValue: 8.00m),
                    IsConvertHoursToDays = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    ConversionRulesJson = table.Column<string>(type: "text", nullable: true),
                    EnableLateThreshold = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    LateThresholdMinutes = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    EnableEarlyLeaveThreshold = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    EarlyLeaveThresholdMinutes = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    IsAttendancePolicyCustomized = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Branches", x => x.BranchID);
                    table.ForeignKey(
                        name: "FK_Branches_FinanceAccounts_CurrentBankFinanceAccountId",
                        column: x => x.CurrentBankFinanceAccountId,
                        principalTable: "FinanceAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Branches_Tenants_TenantID",
                        column: x => x.TenantID,
                        principalTable: "Tenants",
                        principalColumn: "TenantID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TenantUsers",
                columns: table => new
                {
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    UserID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Role = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, defaultValue: "STAFF"),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    AssignedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TenantUsers", x => new { x.TenantID, x.UserID });
                    table.ForeignKey(
                        name: "FK_TenantUsers_Tenants_TenantID",
                        column: x => x.TenantID,
                        principalTable: "Tenants",
                        principalColumn: "TenantID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TenantUsers_Users_UserID",
                        column: x => x.UserID,
                        principalTable: "Users",
                        principalColumn: "UserID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WalletTransactions",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    TransactionCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    BalanceBefore = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    BalanceAfter = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Description = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    PaymentMethod = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "SUCCESS"),
                    ReferenceCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Metadata = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    OrderCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    RequestedAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    TransferContent = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SepayTransactionId = table.Column<long>(type: "bigint", nullable: true),
                    ReconciliationOrderCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WalletTransactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WalletTransactions_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "TenantID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Employees",
                columns: table => new
                {
                    EmployeeID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BranchID = table.Column<Guid>(type: "uuid", nullable: false),
                    UserID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    EmployeeCode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    FullName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CitizenId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DateOfBirth = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    Gender = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Email = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Address = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    StartDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    AvatarUrl = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    FaceDescriptor = table.Column<string>(type: "text", nullable: true),
                    FaceImageUrls = table.Column<string>(type: "text", nullable: true),
                    FaceRegisteredAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SalaryType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "monthly"),
                    BaseRate = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    HasLaborContract = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    InsuranceBaseSalary = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    OtWeekday = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    OtSunday = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    BankAccountNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    BankName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    BankAccountHolder = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    DebtAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "active"),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Employees", x => x.EmployeeID);
                    table.ForeignKey(
                        name: "FK_Employees_Branches_BranchID",
                        column: x => x.BranchID,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Employees_Users_UserID",
                        column: x => x.UserID,
                        principalTable: "Users",
                        principalColumn: "UserID",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "Products",
                columns: table => new
                {
                    ProductID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BranchID = table.Column<Guid>(type: "uuid", nullable: false),
                    CategoryID = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Barcode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    BaseUnit = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    CostPrice = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    MinStock = table.Column<decimal>(type: "numeric(12,2)", nullable: false, defaultValue: 0.00m),
                    MaxStock = table.Column<decimal>(type: "numeric(12,2)", nullable: false, defaultValue: 1000.00m),
                    VatRate = table.Column<decimal>(type: "numeric(5,2)", nullable: false, defaultValue: 0.00m),
                    TaxCategory = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ProductType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "STANDARD"),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "Active"),
                    ImageUrls = table.Column<List<string>>(type: "text[]", nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    InternalNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    HasBatches = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    NearExpiryThresholdDays = table.Column<int>(type: "integer", nullable: true),
                    IsFavorite = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    IsRawMaterial = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    SellRawByWeight = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    EligibleForVatReduction = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Products", x => x.ProductID);
                    table.ForeignKey(
                        name: "FK_Products_Branches_BranchID",
                        column: x => x.BranchID,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Products_Categories_CategoryID",
                        column: x => x.CategoryID,
                        principalTable: "Categories",
                        principalColumn: "CategoryID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ShiftConfigs",
                columns: table => new
                {
                    ShiftConfigID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BranchID = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchIds = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    ShiftCode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ShiftName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    StartTime = table.Column<TimeSpan>(type: "interval", nullable: false),
                    EndTime = table.Column<TimeSpan>(type: "interval", nullable: false),
                    DurationHours = table.Column<decimal>(type: "numeric(4,2)", nullable: false, defaultValue: 4.00m),
                    IsCheckInNextDay = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    Description = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShiftConfigs", x => x.ShiftConfigID);
                    table.ForeignKey(
                        name: "FK_ShiftConfigs_Branches_BranchID",
                        column: x => x.BranchID,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ShiftZReports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    TillId = table.Column<Guid>(type: "uuid", nullable: false),
                    ShiftCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ShiftName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CashierUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    OpenedScheduleId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosedScheduleId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReceiverUserId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PrevShiftId = table.Column<Guid>(type: "uuid", nullable: true),
                    OpenedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    BusinessDate = table.Column<DateOnly>(type: "date", nullable: false),
                    OpeningFloatExpected = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    OpeningFloat = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    OpeningDiscrepancy = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalCashIn = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalCashOut = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalBankRevenue = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalOrdersCount = table.Column<int>(type: "integer", nullable: false),
                    ExpectedCash = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    ActualCashCounted = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    Discrepancy = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    DiscrepancyReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ClosingVersion = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    DestinationFundId = table.Column<Guid>(type: "uuid", nullable: true),
                    RetainedFloatAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    DroppedToSafeAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    TotalCashSales = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    HandoverStatus = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ClosingStartedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosingStartedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ClosedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ParticipantsJson = table.Column<string>(type: "jsonb", nullable: false, defaultValue: "[]"),
                    ForceCloseReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    SnapshotLocked = table.Column<bool>(type: "boolean", nullable: false),
                    CashbookPostingStatus = table.Column<int>(type: "integer", nullable: false),
                    BusinessDayClosingId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShiftZReports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShiftZReports_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ShiftZReports_FinanceAccounts_DestinationFundId",
                        column: x => x.DestinationFundId,
                        principalTable: "FinanceAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ShiftZReports_ShiftZReports_PrevShiftId",
                        column: x => x.PrevShiftId,
                        principalTable: "ShiftZReports",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Stocktakes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    Scope = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, defaultValue: "LOT"),
                    ReasonType = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, defaultValue: "PERIODIC"),
                    Status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, defaultValue: "DRAFT"),
                    CreatedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    SubmittedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ReviewedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ReviewNote = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Stocktakes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Stocktakes_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Suppliers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: true),
                    Code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    TradeName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    ContactPerson = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Email = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    Address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    TaxCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    CompanyName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    InvoiceAddress = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    BankName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    BankAccount = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    AccountHolder = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Suppliers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Suppliers_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Transfers",
                columns: table => new
                {
                    TransferID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    TransferCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    FromBranchID = table.Column<Guid>(type: "uuid", nullable: false),
                    ToBranchID = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "Draft"),
                    CompletionResult = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Origin = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "OwnerAllocation"),
                    Priority = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "Normal"),
                    TransferRequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    RelatedOrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    SubmittedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SubmittedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceConfirmedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    SourceConfirmedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DispatchedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    DispatchedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReceivedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ReceivedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExpectedDeliveryDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CreatedByStaff = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DiscrepancyNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CancelReason = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    CancelledAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CancelledByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    HasDiscrepancy = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    IsStockReserved = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    IsFavorite = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    RowVersion = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Transfers", x => x.TransferID);
                    table.ForeignKey(
                        name: "FK_Transfers_Branches_FromBranchID",
                        column: x => x.FromBranchID,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Transfers_Branches_ToBranchID",
                        column: x => x.ToBranchID,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Transfers_TransferRequests_TransferRequestId",
                        column: x => x.TransferRequestId,
                        principalTable: "TransferRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EmployeeAllowances",
                columns: table => new
                {
                    AllowanceID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    EmployeeID = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmployeeAllowances", x => x.AllowanceID);
                    table.ForeignKey(
                        name: "FK_EmployeeAllowances_Employees_EmployeeID",
                        column: x => x.EmployeeID,
                        principalTable: "Employees",
                        principalColumn: "EmployeeID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Payslips",
                columns: table => new
                {
                    PayslipID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EmployeeID = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchID = table.Column<Guid>(type: "uuid", nullable: false),
                    PayslipCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    PeriodMonth = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    SalaryType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "MONTHLY"),
                    BaseRate = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    InsuranceBaseSalary = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    StandardDays = table.Column<decimal>(type: "numeric(5,2)", nullable: false, defaultValue: 26.00m),
                    StandardDayHours = table.Column<decimal>(type: "numeric(5,2)", nullable: false, defaultValue: 8.00m),
                    WorkedDays = table.Column<decimal>(type: "numeric(5,2)", nullable: false, defaultValue: 0.00m),
                    TotalWorkHours = table.Column<decimal>(type: "numeric(7,2)", nullable: false, defaultValue: 0.00m),
                    TotalShifts = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    OtHours = table.Column<decimal>(type: "numeric(5,2)", nullable: false, defaultValue: 0.00m),
                    PaidLeaveDays = table.Column<decimal>(type: "numeric(5,2)", nullable: false, defaultValue: 0.00m),
                    UnpaidLeaveDays = table.Column<decimal>(type: "numeric(5,2)", nullable: false, defaultValue: 0.00m),
                    TotalLateMinutes = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    TotalEarlyLeaveMinutes = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    BaseSalaryEarned = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    OvertimePay = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    TotalAllowance = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    AllowancesDetailJson = table.Column<string>(type: "text", nullable: true),
                    TotalEarnings = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    AdvanceDeduction = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    RemainingDebt = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    SocialInsurance = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    TotalDeductions = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    NetSalary = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "UNPAID"),
                    PaidAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    PaymentMethod = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    PaidBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    BankAccountNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    BankName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    BankAccountHolder = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CashbookEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                    CashbookVoucherCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ApprovedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Payslips", x => x.PayslipID);
                    table.ForeignKey(
                        name: "FK_Payslips_Branches_BranchID",
                        column: x => x.BranchID,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payslips_CashbookEntries_CashbookEntryId",
                        column: x => x.CashbookEntryId,
                        principalTable: "CashbookEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Payslips_Employees_EmployeeID",
                        column: x => x.EmployeeID,
                        principalTable: "Employees",
                        principalColumn: "EmployeeID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProductComponents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ParentProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    ComponentProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,4)", nullable: false, defaultValue: 1m),
                    SortOrder = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductComponents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProductComponents_Products_ComponentProductId",
                        column: x => x.ComponentProductId,
                        principalTable: "Products",
                        principalColumn: "ProductID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductComponents_Products_ParentProductId",
                        column: x => x.ParentProductId,
                        principalTable: "Products",
                        principalColumn: "ProductID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProductionOrders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,3)", nullable: false),
                    ProductStockBefore = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0m),
                    ProductStockAfter = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0m),
                    TotalCost = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "Completed"),
                    CreatedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false, defaultValue: "Chủ cửa hàng"),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductionOrders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProductionOrders_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductionOrders_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "ProductID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProductUnits",
                columns: table => new
                {
                    UnitID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ProductID = table.Column<Guid>(type: "uuid", nullable: false),
                    UnitName = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ConversionRate = table.Column<decimal>(type: "numeric(10,2)", nullable: false, defaultValue: 1.00m),
                    Price = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    Barcode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    IsBaseUnit = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    IsPurchaseUnit = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductUnits", x => x.UnitID);
                    table.ForeignKey(
                        name: "FK_ProductUnits_Products_ProductID",
                        column: x => x.ProductID,
                        principalTable: "Products",
                        principalColumn: "ProductID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PromotionConditions",
                columns: table => new
                {
                    ConditionID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantID = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    PromotionID = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductID = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductRole = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "BUY"),
                    MinQty = table.Column<decimal>(type: "numeric(12,2)", nullable: false, defaultValue: 1.00m),
                    DiscountValue = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    Note = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PromotionConditions", x => x.ConditionID);
                    table.ForeignKey(
                        name: "FK_PromotionConditions_Products_ProductID",
                        column: x => x.ProductID,
                        principalTable: "Products",
                        principalColumn: "ProductID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PromotionConditions_Promotions_PromotionID",
                        column: x => x.PromotionID,
                        principalTable: "Promotions",
                        principalColumn: "PromotionID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Orders",
                columns: table => new
                {
                    OrderID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BranchID = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerID = table.Column<Guid>(type: "uuid", nullable: true),
                    ShiftID = table.Column<Guid>(type: "uuid", nullable: true),
                    PaymentAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    FinanceAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    OrderCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    OrderDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    BusinessDate = table.Column<DateOnly>(type: "date", nullable: false),
                    BusinessDayClosingId = table.Column<Guid>(type: "uuid", nullable: true),
                    TotalAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    DiscountAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    FinalAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    ReturnedAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    DebtOffsetAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    DepositAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    PaymentMethod = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, defaultValue: "CASH"),
                    PaymentStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "PAID"),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "Completed"),
                    CashierName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    FulfilledByCashierName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    FulfilledAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ExpectedPickupDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    AppliedPromotionId = table.Column<Guid>(type: "uuid", nullable: true),
                    AppliedPromotionSummary = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    PromotionDiscountAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    AppliedVoucherCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    VoucherDiscountAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    PointsRedeemed = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    PointsDiscountAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Orders", x => x.OrderID);
                    table.ForeignKey(
                        name: "FK_Orders_Branches_BranchID",
                        column: x => x.BranchID,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Orders_Customers_CustomerID",
                        column: x => x.CustomerID,
                        principalTable: "Customers",
                        principalColumn: "CustomerID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Orders_FinanceAccounts_FinanceAccountId",
                        column: x => x.FinanceAccountId,
                        principalTable: "FinanceAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Orders_ShiftZReports_ShiftID",
                        column: x => x.ShiftID,
                        principalTable: "ShiftZReports",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "ShiftCashMovements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ShiftId = table.Column<Guid>(type: "uuid", nullable: false),
                    MovementType = table.Column<int>(type: "integer", nullable: false),
                    Category = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    CreatedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ApprovedBy = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    ApprovedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    RejectionReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsConfirmedByOwner = table.Column<bool>(type: "boolean", nullable: false),
                    ConfirmedByOwnerAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    PostedAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShiftCashMovements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShiftCashMovements_ShiftZReports_ShiftId",
                        column: x => x.ShiftId,
                        principalTable: "ShiftZReports",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BranchStocks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    SupplierId = table.Column<Guid>(type: "uuid", nullable: true),
                    BatchCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ManufactureDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ExpiryDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    QuantityOnHand = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0.000m),
                    QuantityReserved = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0.000m),
                    QuantityQuarantined = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0.000m),
                    LandedCostPerUnit = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    RetailPrice = table.Column<decimal>(type: "numeric(18,2)", nullable: true),
                    FefoDiscountPercent = table.Column<decimal>(type: "numeric(5,2)", nullable: false, defaultValue: 0.00m),
                    IsFefoDiscountActive = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    FefoDiscountStartAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FefoDiscountEndAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "Active"),
                    ShelfLocation = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ZoneArea = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    RowVersion = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BranchStocks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BranchStocks_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BranchStocks_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "ProductID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BranchStocks_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "GoodsReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    SupplierId = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "DRAFT"),
                    InvoiceNo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SubTotal = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    DiscountAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    SupplierExpenseAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    GrandTotal = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    PaidAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    PaymentMethod = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CancelledByUserId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    CancelledAtUtc = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CancellationReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoodsReceipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GoodsReceipts_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GoodsReceipts_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GoodsReceipts_Users_CancelledByUserId",
                        column: x => x.CancelledByUserId,
                        principalTable: "Users",
                        principalColumn: "UserID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TransferDetails",
                columns: table => new
                {
                    TransferDetailID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    TransferID = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    SentQuantity = table.Column<decimal>(type: "numeric(12,2)", nullable: false, defaultValue: 0.00m),
                    ReceivedQuantity = table.Column<decimal>(type: "numeric(12,2)", nullable: false, defaultValue: 0.00m),
                    DamagedQuantity = table.Column<decimal>(type: "numeric(12,2)", nullable: false, defaultValue: 0.00m),
                    PackagingUnit = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    BatchNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    BranchStockId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExpiryDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    UnitPrice = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    LineStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "Pending"),
                    DiscrepancyReason = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    Note = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransferDetails", x => x.TransferDetailID);
                    table.ForeignKey(
                        name: "FK_TransferDetails_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "ProductID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TransferDetails_Transfers_TransferID",
                        column: x => x.TransferID,
                        principalTable: "Transfers",
                        principalColumn: "TransferID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TransferStatusHistories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    TransferId = table.Column<Guid>(type: "uuid", nullable: false),
                    FromStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ToStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorBranchId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActorRole = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Action = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransferStatusHistories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TransferStatusHistories_Transfers_TransferId",
                        column: x => x.TransferId,
                        principalTable: "Transfers",
                        principalColumn: "TransferID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EmployeeSchedules",
                columns: table => new
                {
                    ScheduleID = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    EmployeeID = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchID = table.Column<Guid>(type: "uuid", nullable: false),
                    ShiftConfigID = table.Column<Guid>(type: "uuid", nullable: true),
                    PayslipID = table.Column<Guid>(type: "uuid", nullable: true),
                    WorkDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    ShiftCode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ShiftName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PlannedStartTime = table.Column<TimeSpan>(type: "interval", nullable: false),
                    PlannedEndTime = table.Column<TimeSpan>(type: "interval", nullable: false),
                    DurationHours = table.Column<decimal>(type: "numeric(4,2)", nullable: false, defaultValue: 4.00m),
                    IsCheckInNextDay = table.Column<bool>(type: "boolean", nullable: false),
                    CheckInTime = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CheckOutTime = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CheckInMethod = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    CheckInFaceImageUrl = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    FaceMatchScore = table.Column<decimal>(type: "numeric(5,2)", nullable: true),
                    CheckOutMethod = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    CheckOutFaceImageUrl = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    LateMinutes = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    EarlyLeaveMinutes = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    OvertimeMinutes = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    ActualWorkHours = table.Column<decimal>(type: "numeric(4,2)", nullable: false, defaultValue: 0.00m),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "draft"),
                    IsLeave = table.Column<bool>(type: "boolean", nullable: false),
                    IsPaidLeave = table.Column<bool>(type: "boolean", nullable: false),
                    ApprovalType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ApprovalStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "NONE"),
                    ApprovalReason = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    ApprovedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmployeeSchedules", x => x.ScheduleID);
                    table.ForeignKey(
                        name: "FK_EmployeeSchedules_Branches_BranchID",
                        column: x => x.BranchID,
                        principalTable: "Branches",
                        principalColumn: "BranchID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeSchedules_Employees_EmployeeID",
                        column: x => x.EmployeeID,
                        principalTable: "Employees",
                        principalColumn: "EmployeeID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeSchedules_Payslips_PayslipID",
                        column: x => x.PayslipID,
                        principalTable: "Payslips",
                        principalColumn: "PayslipID",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_EmployeeSchedules_ShiftConfigs_ShiftConfigID",
                        column: x => x.ShiftConfigID,
                        principalTable: "ShiftConfigs",
                        principalColumn: "ShiftConfigID",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "ProductionOrderDetails",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ProductionOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    ComponentProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductCodeSnapshot = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ProductNameSnapshot = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    BaseUnitSnapshot = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    PerUnitQty = table.Column<decimal>(type: "numeric(18,4)", nullable: false),
                    RequiredQty = table.Column<decimal>(type: "numeric(18,4)", nullable: false),
                    StockBefore = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0m),
                    StockAfter = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0m),
                    UnitCostSnapshot = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductionOrderDetails", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProductionOrderDetails_ProductionOrders_ProductionOrderId",
                        column: x => x.ProductionOrderId,
                        principalTable: "ProductionOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductionOrderDetails_Products_ComponentProductId",
                        column: x => x.ComponentProductId,
                        principalTable: "Products",
                        principalColumn: "ProductID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderDetails",
                columns: table => new
                {
                    OrderDetailID = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderID = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductID = table.Column<Guid>(type: "uuid", nullable: false),
                    PromotionID = table.Column<Guid>(type: "uuid", nullable: true),
                    BatchID = table.Column<Guid>(type: "uuid", nullable: true),
                    BatchCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    BatchExpiryDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    StockAllocationsJson = table.Column<string>(type: "text", nullable: true),
                    LineNumber = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    Qty = table.Column<decimal>(type: "numeric(12,2)", nullable: false, defaultValue: 1.00m),
                    UnitPrice = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    DiscountAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    ActualPrice = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    CostPriceAtSale = table.Column<decimal>(type: "numeric(18,4)", nullable: false, defaultValue: 0.0000m),
                    IsGift = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    ProductUnitID = table.Column<Guid>(type: "uuid", nullable: true),
                    UnitName = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ConversionRate = table.Column<decimal>(type: "numeric(18,4)", nullable: false, defaultValue: 1.00m),
                    AppliedVatRate = table.Column<decimal>(type: "numeric(5,4)", nullable: false, defaultValue: 0.01m),
                    VatAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderDetails", x => x.OrderDetailID);
                    table.ForeignKey(
                        name: "FK_OrderDetails_Orders_OrderID",
                        column: x => x.OrderID,
                        principalTable: "Orders",
                        principalColumn: "OrderID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDetails_ProductUnits_ProductUnitID",
                        column: x => x.ProductUnitID,
                        principalTable: "ProductUnits",
                        principalColumn: "UnitID",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_OrderDetails_Products_ProductID",
                        column: x => x.ProductID,
                        principalTable: "Products",
                        principalColumn: "ProductID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderDetails_Promotions_PromotionID",
                        column: x => x.PromotionID,
                        principalTable: "Promotions",
                        principalColumn: "PromotionID",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "StocktakeDetails",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    StocktakeId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchStockId = table.Column<Guid>(type: "uuid", nullable: true),
                    BatchCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ManufactureDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ExpiryDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    UnitCost = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    SystemQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0.000m),
                    GoodQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0.000m),
                    DefectiveQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0.000m),
                    DamagedQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0.000m),
                    NearExpiryQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0.000m),
                    ExpiredQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0.000m),
                    ActualQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0.000m),
                    VarianceQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0.000m),
                    DefectiveReasonCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    NearExpiryAction = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DamagedAction = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ExpiredAction = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ReturnedQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0.000m),
                    OriginalGrnId = table.Column<Guid>(type: "uuid", nullable: true),
                    OriginalGrnLineId = table.Column<Guid>(type: "uuid", nullable: true),
                    OriginalGrnCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    SupplierId = table.Column<Guid>(type: "uuid", nullable: true),
                    EvidenceUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StocktakeDetails", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StocktakeDetails_BranchStocks_BranchStockId",
                        column: x => x.BranchStockId,
                        principalTable: "BranchStocks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_StocktakeDetails_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "ProductID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StocktakeDetails_Stocktakes_StocktakeId",
                        column: x => x.StocktakeId,
                        principalTable: "Stocktakes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GoodsReceiptDetails",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    GoodsReceiptId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    UnitId = table.Column<Guid>(type: "uuid", nullable: true),
                    UnitName = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, defaultValue: ""),
                    ConversionRate = table.Column<decimal>(type: "numeric(18,4)", nullable: false, defaultValue: 1.0000m),
                    ReceivedQty = table.Column<decimal>(type: "numeric(18,3)", nullable: false, defaultValue: 0.000m),
                    UnitPrice = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    DiscountAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    LineAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0.00m),
                    PurchaseUnitCost = table.Column<decimal>(type: "numeric(18,4)", nullable: false, defaultValue: 0.0000m),
                    BatchCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ManufactureDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ExpiryDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    BranchStockId = table.Column<Guid>(type: "uuid", nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoodsReceiptDetails", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GoodsReceiptDetails_BranchStocks_BranchStockId",
                        column: x => x.BranchStockId,
                        principalTable: "BranchStocks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GoodsReceiptDetails_GoodsReceipts_GoodsReceiptId",
                        column: x => x.GoodsReceiptId,
                        principalTable: "GoodsReceipts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GoodsReceiptDetails_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "ProductID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SupplierDebtHistories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    SupplierId = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchId = table.Column<Guid>(type: "uuid", nullable: true),
                    GoodsReceiptId = table.Column<Guid>(type: "uuid", nullable: true),
                    TransactionDate = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    DocType = table.Column<int>(type: "integer", nullable: false),
                    DocNo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Direction = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    BalanceAfter = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    CreatedByName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    PaymentMethod = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ReferenceNo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierDebtHistories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupplierDebtHistories_GoodsReceipts_GoodsReceiptId",
                        column: x => x.GoodsReceiptId,
                        principalTable: "GoodsReceipts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_SupplierDebtHistories_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleApprovalRequests",
                columns: table => new
                {
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ScheduleID = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployeeID = table.Column<Guid>(type: "uuid", nullable: false),
                    BranchID = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "Pending"),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    EvidenceImageUrls = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'[]'::text"),
                    LeaveType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    IsPaidLeave = table.Column<bool>(type: "boolean", nullable: false),
                    RequestedCheckInTime = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    RequestedCheckOutTime = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ApprovedCheckInTime = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    ApprovedCheckOutTime = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    RequestedOvertimeMinutes = table.Column<int>(type: "integer", nullable: true),
                    ApprovedOvertimeMinutes = table.Column<int>(type: "integer", nullable: true),
                    ReviewNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ApprovedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleApprovalRequests", x => x.RequestId);
                    table.ForeignKey(
                        name: "FK_ScheduleApprovalRequests_EmployeeSchedules_ScheduleID",
                        column: x => x.ScheduleID,
                        principalTable: "EmployeeSchedules",
                        principalColumn: "ScheduleID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScheduleApprovalRequests_Employees_EmployeeID",
                        column: x => x.EmployeeID,
                        principalTable: "Employees",
                        principalColumn: "EmployeeID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_ActorID",
                table: "AuditLogs",
                column: "ActorID");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_TenantID",
                table: "AuditLogs",
                column: "TenantID");

            migrationBuilder.CreateIndex(
                name: "IX_Branches_CurrentBankFinanceAccountId",
                table: "Branches",
                column: "CurrentBankFinanceAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Branches_TenantID_BranchCode",
                table: "Branches",
                columns: new[] { "TenantID", "BranchCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BranchStocks_BranchId",
                table: "BranchStocks",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_BranchStocks_ProductId",
                table: "BranchStocks",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_BranchStocks_SupplierId",
                table: "BranchStocks",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_BranchStocks_TenantId_BranchId_ProductId_SupplierId_BatchCo~",
                table: "BranchStocks",
                columns: new[] { "TenantId", "BranchId", "ProductId", "SupplierId", "BatchCode", "ExpiryDate" });

            migrationBuilder.CreateIndex(
                name: "IX_BusinessDayClosings_SupersedesClosingId",
                table: "BusinessDayClosings",
                column: "SupersedesClosingId");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessDayClosings_TenantId_BranchId_BusinessDate_IsActive",
                table: "BusinessDayClosings",
                columns: new[] { "TenantId", "BranchId", "BusinessDate", "IsActive" },
                unique: true,
                filter: "\"IsActive\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessDayClosings_TenantId_BranchId_BusinessDate_Version",
                table: "BusinessDayClosings",
                columns: new[] { "TenantId", "BranchId", "BusinessDate", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BusinessDayClosings_TenantId_ReferenceCode",
                table: "BusinessDayClosings",
                columns: new[] { "TenantId", "ReferenceCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CashbookEntries_TenantId_AccountId_OccurredAtUtc",
                table: "CashbookEntries",
                columns: new[] { "TenantId", "AccountId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CashbookEntries_TenantId_SourceType_SourceId",
                table: "CashbookEntries",
                columns: new[] { "TenantId", "SourceType", "SourceId" });

            migrationBuilder.CreateIndex(
                name: "IX_CashbookEntries_TenantId_TaxTreatment_OccurredAtUtc",
                table: "CashbookEntries",
                columns: new[] { "TenantId", "TaxTreatment", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Categories_TenantID_CategoryCode",
                table: "Categories",
                columns: new[] { "TenantID", "CategoryCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Categories_TenantID_Name",
                table: "Categories",
                columns: new[] { "TenantID", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_Customers_TenantID_CustomerCode",
                table: "Customers",
                columns: new[] { "TenantID", "CustomerCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Customers_TenantID_Phone",
                table: "Customers",
                columns: new[] { "TenantID", "Phone" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeAllowances_EmployeeID",
                table: "EmployeeAllowances",
                column: "EmployeeID");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_BranchID",
                table: "Employees",
                column: "BranchID");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_TenantID_CitizenId",
                table: "Employees",
                columns: new[] { "TenantID", "CitizenId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_TenantID_EmployeeCode",
                table: "Employees",
                columns: new[] { "TenantID", "EmployeeCode" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_UserID",
                table: "Employees",
                column: "UserID");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeSchedules_BranchID",
                table: "EmployeeSchedules",
                column: "BranchID");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeSchedules_EmployeeID",
                table: "EmployeeSchedules",
                column: "EmployeeID");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeSchedules_PayslipID",
                table: "EmployeeSchedules",
                column: "PayslipID");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeSchedules_ShiftConfigID",
                table: "EmployeeSchedules",
                column: "ShiftConfigID");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeSchedules_TenantId_BranchID_WorkDate",
                table: "EmployeeSchedules",
                columns: new[] { "TenantId", "BranchID", "WorkDate" });

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeSchedules_TenantId_EmployeeID_WorkDate",
                table: "EmployeeSchedules",
                columns: new[] { "TenantId", "EmployeeID", "WorkDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseVouchers_DueDate",
                table: "ExpenseVouchers",
                column: "DueDate",
                filter: "\"DueDate\" IS NOT NULL AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseVouchers_HouseholdTaxSnapshotId",
                table: "ExpenseVouchers",
                column: "HouseholdTaxSnapshotId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseVouchers_TenantId_BranchId_ExpenseDate",
                table: "ExpenseVouchers",
                columns: new[] { "TenantId", "BranchId", "ExpenseDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseVouchers_TenantId_HouseholdTaxSnapshotId",
                table: "ExpenseVouchers",
                columns: new[] { "TenantId", "HouseholdTaxSnapshotId" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseVouchers_TenantId_Nature",
                table: "ExpenseVouchers",
                columns: new[] { "TenantId", "Nature" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseVouchers_TenantId_ReferenceCode",
                table: "ExpenseVouchers",
                columns: new[] { "TenantId", "ReferenceCode" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseVouchers_TenantId_Status",
                table: "ExpenseVouchers",
                columns: new[] { "TenantId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_FinanceAccounts_OneActiveCashFundPerBranch",
                table: "FinanceAccounts",
                columns: new[] { "TenantId", "BranchId", "AccountType" },
                unique: true,
                filter: "\"BranchId\" IS NOT NULL AND \"IsActive\" = TRUE AND NOT \"IsDeleted\" AND \"AccountType\" IN (1, 2)");

            migrationBuilder.CreateIndex(
                name: "IX_FinanceAccounts_TenantId_AccountType",
                table: "FinanceAccounts",
                columns: new[] { "TenantId", "AccountType" });

            migrationBuilder.CreateIndex(
                name: "IX_FinanceAccounts_TenantId_BankCode_AccountNumber",
                table: "FinanceAccounts",
                columns: new[] { "TenantId", "BankCode", "AccountNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_FinanceAccounts_TenantId_BranchId",
                table: "FinanceAccounts",
                columns: new[] { "TenantId", "BranchId" });

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceiptDetails_BranchStockId",
                table: "GoodsReceiptDetails",
                column: "BranchStockId");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceiptDetails_GoodsReceiptId",
                table: "GoodsReceiptDetails",
                column: "GoodsReceiptId");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceiptDetails_ProductId",
                table: "GoodsReceiptDetails",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceipts_BranchId",
                table: "GoodsReceipts",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceipts_CancelledByUserId",
                table: "GoodsReceipts",
                column: "CancelledByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceipts_SupplierId",
                table: "GoodsReceipts",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceipts_TenantId_Code",
                table: "GoodsReceipts",
                columns: new[] { "TenantId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HouseholdTaxSnapshots_Tenant_Period_Active",
                table: "HouseholdTaxSnapshots",
                columns: new[] { "TenantId", "BranchId", "PeriodType", "Year", "PeriodNumber" },
                unique: true,
                filter: "\"Status\" = 1")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_HouseholdTaxSnapshots_Tenant_Period_Revision",
                table: "HouseholdTaxSnapshots",
                columns: new[] { "TenantId", "BranchId", "PeriodType", "Year", "PeriodNumber", "RevisionNumber" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_IdempotencyRecords_TenantId_Endpoint_Key",
                table: "IdempotencyRecords",
                columns: new[] { "TenantId", "Endpoint", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LoyaltyPointAdjustments_CustomerId",
                table: "LoyaltyPointAdjustments",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_LoyaltyPointAdjustments_TenantId_CustomerId_CreatedAt",
                table: "LoyaltyPointAdjustments",
                columns: new[] { "TenantId", "CustomerId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_LoyaltyPointAdjustments_TenantId_TransactionCode",
                table: "LoyaltyPointAdjustments",
                columns: new[] { "TenantId", "TransactionCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LoyaltySettings_TenantID",
                table: "LoyaltySettings",
                column: "TenantID",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_TenantId_RecipientUserId_IsRead_CreatedAt",
                table: "Notifications",
                columns: new[] { "TenantId", "RecipientUserId", "IsRead", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_OrderDetails_OrderID",
                table: "OrderDetails",
                column: "OrderID");

            migrationBuilder.CreateIndex(
                name: "IX_OrderDetails_ProductID",
                table: "OrderDetails",
                column: "ProductID");

            migrationBuilder.CreateIndex(
                name: "IX_OrderDetails_ProductUnitID",
                table: "OrderDetails",
                column: "ProductUnitID");

            migrationBuilder.CreateIndex(
                name: "IX_OrderDetails_PromotionID",
                table: "OrderDetails",
                column: "PromotionID");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_AppliedPromotionId",
                table: "Orders",
                column: "AppliedPromotionId");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_AppliedVoucherCode",
                table: "Orders",
                column: "AppliedVoucherCode");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_BranchID",
                table: "Orders",
                column: "BranchID");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_CustomerID",
                table: "Orders",
                column: "CustomerID");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_FinanceAccountId",
                table: "Orders",
                column: "FinanceAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_ShiftID",
                table: "Orders",
                column: "ShiftID");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_TenantId_BranchID_BusinessDate",
                table: "Orders",
                columns: new[] { "TenantId", "BranchID", "BusinessDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_TenantId_OrderCode",
                table: "Orders",
                columns: new[] { "TenantId", "OrderCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_TenantId_IdempotencyKey",
                table: "OutboxMessages",
                columns: new[] { "TenantId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_TenantId_Status_NextAttemptAtUtc",
                table: "OutboxMessages",
                columns: new[] { "TenantId", "Status", "NextAttemptAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTransactions_FinanceAccountId",
                table: "PaymentTransactions",
                column: "FinanceAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTransactions_TenantId_BankTransactionId",
                table: "PaymentTransactions",
                columns: new[] { "TenantId", "BankTransactionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTransactions_TenantId_BranchId_TransactionDate",
                table: "PaymentTransactions",
                columns: new[] { "TenantId", "BranchId", "TransactionDate" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTransactions_TenantId_FinanceAccountId_TransactionDa~",
                table: "PaymentTransactions",
                columns: new[] { "TenantId", "FinanceAccountId", "TransactionDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Payslips_BranchID",
                table: "Payslips",
                column: "BranchID");

            migrationBuilder.CreateIndex(
                name: "IX_Payslips_CashbookEntryId",
                table: "Payslips",
                column: "CashbookEntryId");

            migrationBuilder.CreateIndex(
                name: "IX_Payslips_EmployeeID",
                table: "Payslips",
                column: "EmployeeID");

            migrationBuilder.CreateIndex(
                name: "IX_Payslips_PayslipCode",
                table: "Payslips",
                column: "PayslipCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payslips_TenantId_BranchID_PeriodMonth",
                table: "Payslips",
                columns: new[] { "TenantId", "BranchID", "PeriodMonth" });

            migrationBuilder.CreateIndex(
                name: "IX_ProductComponents_ComponentProductId",
                table: "ProductComponents",
                column: "ComponentProductId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductComponents_ParentProductId",
                table: "ProductComponents",
                column: "ParentProductId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductComponents_TenantId_ParentProductId_ComponentProduct~",
                table: "ProductComponents",
                columns: new[] { "TenantId", "ParentProductId", "ComponentProductId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionOrderDetails_ComponentProductId",
                table: "ProductionOrderDetails",
                column: "ComponentProductId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionOrderDetails_ProductionOrderId",
                table: "ProductionOrderDetails",
                column: "ProductionOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionOrders_BranchId",
                table: "ProductionOrders",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionOrders_ProductId",
                table: "ProductionOrders",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionOrders_TenantId_BranchId_CreatedAt",
                table: "ProductionOrders",
                columns: new[] { "TenantId", "BranchId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ProductionOrders_TenantId_Code",
                table: "ProductionOrders",
                columns: new[] { "TenantId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Products_BranchID",
                table: "Products",
                column: "BranchID");

            migrationBuilder.CreateIndex(
                name: "IX_Products_CategoryID",
                table: "Products",
                column: "CategoryID");

            migrationBuilder.CreateIndex(
                name: "IX_Products_TenantID_BranchID_Barcode",
                table: "Products",
                columns: new[] { "TenantID", "BranchID", "Barcode" },
                unique: true,
                filter: "\"IsDeleted\" = false AND \"Barcode\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Products_TenantID_BranchID_ProductCode",
                table: "Products",
                columns: new[] { "TenantID", "BranchID", "ProductCode" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_ProductUnits_ProductID",
                table: "ProductUnits",
                column: "ProductID");

            migrationBuilder.CreateIndex(
                name: "IX_PromotionConditions_ProductID",
                table: "PromotionConditions",
                column: "ProductID");

            migrationBuilder.CreateIndex(
                name: "IX_PromotionConditions_PromotionID",
                table: "PromotionConditions",
                column: "PromotionID");

            migrationBuilder.CreateIndex(
                name: "IX_PromotionConditions_TenantID_PromotionID_ProductID_ProductR~",
                table: "PromotionConditions",
                columns: new[] { "TenantID", "PromotionID", "ProductID", "ProductRole" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Promotions_TenantID_PromotionCode",
                table: "Promotions",
                columns: new[] { "TenantID", "PromotionCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleApprovalRequests_EmployeeID",
                table: "ScheduleApprovalRequests",
                column: "EmployeeID");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleApprovalRequests_ScheduleID",
                table: "ScheduleApprovalRequests",
                column: "ScheduleID");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleApprovalRequests_TenantId_BranchID_Status",
                table: "ScheduleApprovalRequests",
                columns: new[] { "TenantId", "BranchID", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleApprovalRequests_TenantId_ScheduleID",
                table: "ScheduleApprovalRequests",
                columns: new[] { "TenantId", "ScheduleID" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleApprovalRequests_TenantId_Status",
                table: "ScheduleApprovalRequests",
                columns: new[] { "TenantId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftCashMovements_ShiftId",
                table: "ShiftCashMovements",
                column: "ShiftId");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftCashMovements_TenantId_OccurredAtUtc",
                table: "ShiftCashMovements",
                columns: new[] { "TenantId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftCashMovements_TenantId_ShiftId",
                table: "ShiftCashMovements",
                columns: new[] { "TenantId", "ShiftId" });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftConfigs_BranchID",
                table: "ShiftConfigs",
                column: "BranchID");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftConfigs_TenantID_BranchID_ShiftCode",
                table: "ShiftConfigs",
                columns: new[] { "TenantID", "BranchID", "ShiftCode" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftZReports_BranchId",
                table: "ShiftZReports",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftZReports_DestinationFundId",
                table: "ShiftZReports",
                column: "DestinationFundId");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftZReports_OneActiveShiftPerBranch",
                table: "ShiftZReports",
                columns: new[] { "TenantId", "BranchId" },
                unique: true,
                filter: "\"Status\" IN (1, 3) AND NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftZReports_PrevShiftId",
                table: "ShiftZReports",
                column: "PrevShiftId");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftZReports_TenantId_BranchId_BusinessDate",
                table: "ShiftZReports",
                columns: new[] { "TenantId", "BranchId", "BusinessDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftZReports_TenantId_BranchId_Status",
                table: "ShiftZReports",
                columns: new[] { "TenantId", "BranchId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftZReports_TenantId_ShiftCode",
                table: "ShiftZReports",
                columns: new[] { "TenantId", "ShiftCode" });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftZReports_TenantId_TillId_Status",
                table: "ShiftZReports",
                columns: new[] { "TenantId", "TillId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_StocktakeDetails_BranchStockId",
                table: "StocktakeDetails",
                column: "BranchStockId");

            migrationBuilder.CreateIndex(
                name: "IX_StocktakeDetails_ProductId",
                table: "StocktakeDetails",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_StocktakeDetails_StocktakeId",
                table: "StocktakeDetails",
                column: "StocktakeId");

            migrationBuilder.CreateIndex(
                name: "IX_Stocktakes_BranchId",
                table: "Stocktakes",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_Stocktakes_TenantId_BranchId_Status",
                table: "Stocktakes",
                columns: new[] { "TenantId", "BranchId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Stocktakes_TenantId_Code",
                table: "Stocktakes",
                columns: new[] { "TenantId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SubscriptionPlans_PlanCode",
                table: "SubscriptionPlans",
                column: "PlanCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupplierDebtHistories_GoodsReceiptId",
                table: "SupplierDebtHistories",
                column: "GoodsReceiptId");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierDebtHistories_SupplierId",
                table: "SupplierDebtHistories",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierDebtHistories_TenantId_BranchId_SupplierId",
                table: "SupplierDebtHistories",
                columns: new[] { "TenantId", "BranchId", "SupplierId" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierDebtHistories_TenantId_GoodsReceiptId",
                table: "SupplierDebtHistories",
                columns: new[] { "TenantId", "GoodsReceiptId" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierDebtHistories_TenantId_IdempotencyKey",
                table: "SupplierDebtHistories",
                columns: new[] { "TenantId", "IdempotencyKey" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierDebtHistories_TenantId_SupplierId_TransactionDate",
                table: "SupplierDebtHistories",
                columns: new[] { "TenantId", "SupplierId", "TransactionDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Suppliers_BranchId",
                table: "Suppliers",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_Suppliers_TenantId_BranchId",
                table: "Suppliers",
                columns: new[] { "TenantId", "BranchId" });

            migrationBuilder.CreateIndex(
                name: "IX_Suppliers_TenantId_BranchId_Phone_Active",
                table: "Suppliers",
                columns: new[] { "TenantId", "BranchId", "Phone" },
                unique: true,
                filter: "NOT \"IsDeleted\" AND \"BranchId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Suppliers_TenantId_Code",
                table: "Suppliers",
                columns: new[] { "TenantId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Suppliers_TenantId_Phone",
                table: "Suppliers",
                columns: new[] { "TenantId", "Phone" });

            migrationBuilder.CreateIndex(
                name: "IX_Suppliers_TenantId_Status",
                table: "Suppliers",
                columns: new[] { "TenantId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Tenants_Code",
                table: "Tenants",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tenants_CurrentPlan",
                table: "Tenants",
                column: "CurrentPlan");

            migrationBuilder.CreateIndex(
                name: "IX_Tenants_Subdomain",
                table: "Tenants",
                column: "Subdomain",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TenantUsers_UserID",
                table: "TenantUsers",
                column: "UserID");

            migrationBuilder.CreateIndex(
                name: "IX_TransferDetails_ProductId",
                table: "TransferDetails",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_TransferDetails_TransferID",
                table: "TransferDetails",
                column: "TransferID");

            migrationBuilder.CreateIndex(
                name: "IX_TransferRequestDetails_TransferRequestId_ProductId",
                table: "TransferRequestDetails",
                columns: new[] { "TransferRequestId", "ProductId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TransferRequests_TenantId_RequestCode",
                table: "TransferRequests",
                columns: new[] { "TenantId", "RequestCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Transfers_FromBranchID",
                table: "Transfers",
                column: "FromBranchID");

            migrationBuilder.CreateIndex(
                name: "IX_Transfers_TenantId_TransferCode",
                table: "Transfers",
                columns: new[] { "TenantId", "TransferCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Transfers_ToBranchID",
                table: "Transfers",
                column: "ToBranchID");

            migrationBuilder.CreateIndex(
                name: "IX_Transfers_TransferRequestId",
                table: "Transfers",
                column: "TransferRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_TransferStatusHistories_TransferId_CreatedAt",
                table: "TransferStatusHistories",
                columns: new[] { "TransferId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Users_Email",
                table: "Users",
                column: "Email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Users_NormalizedEmail",
                table: "Users",
                column: "NormalizedEmail",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Users_NormalizedPhone",
                table: "Users",
                column: "NormalizedPhone",
                unique: true,
                filter: "\"NormalizedPhone\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Users_Phone",
                table: "Users",
                column: "Phone",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Users_UserName",
                table: "Users",
                column: "UserName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VoucherCodes_PromotionID",
                table: "VoucherCodes",
                column: "PromotionID");

            migrationBuilder.CreateIndex(
                name: "IX_VoucherCodes_TenantID_Code",
                table: "VoucherCodes",
                columns: new[] { "TenantID", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VoucherCodes_TenantID_PromotionID_Status",
                table: "VoucherCodes",
                columns: new[] { "TenantID", "PromotionID", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_WalletTransactions_OrderCode",
                table: "WalletTransactions",
                column: "OrderCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WalletTransactions_ReferenceCode",
                table: "WalletTransactions",
                column: "ReferenceCode");

            migrationBuilder.CreateIndex(
                name: "IX_WalletTransactions_SepayReference",
                table: "WalletTransactions",
                column: "ReferenceCode",
                unique: true,
                filter: "\"Type\" = 'TOPUP' AND \"Status\" IN ('SUCCESS', 'REVIEW') AND \"ReferenceCode\" IS NOT NULL AND \"ReferenceCode\" <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_WalletTransactions_SepayTransactionId",
                table: "WalletTransactions",
                column: "SepayTransactionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WalletTransactions_TenantId",
                table: "WalletTransactions",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_WalletTransactions_TransactionCode",
                table: "WalletTransactions",
                column: "TransactionCode",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditLogs");

            migrationBuilder.DropTable(
                name: "BusinessDayClosings");

            migrationBuilder.DropTable(
                name: "EmployeeAllowances");

            migrationBuilder.DropTable(
                name: "ExpenseVouchers");

            migrationBuilder.DropTable(
                name: "GoodsReceiptDetails");

            migrationBuilder.DropTable(
                name: "IdempotencyRecords");

            migrationBuilder.DropTable(
                name: "LoyaltyPointAdjustments");

            migrationBuilder.DropTable(
                name: "LoyaltySettings");

            migrationBuilder.DropTable(
                name: "Notifications");

            migrationBuilder.DropTable(
                name: "OrderDetails");

            migrationBuilder.DropTable(
                name: "OutboxMessages");

            migrationBuilder.DropTable(
                name: "PaymentTransactions");

            migrationBuilder.DropTable(
                name: "PlatformSettings");

            migrationBuilder.DropTable(
                name: "ProductComponents");

            migrationBuilder.DropTable(
                name: "ProductionOrderDetails");

            migrationBuilder.DropTable(
                name: "PromotionConditions");

            migrationBuilder.DropTable(
                name: "ScheduleApprovalRequests");

            migrationBuilder.DropTable(
                name: "ShiftCashMovements");

            migrationBuilder.DropTable(
                name: "StocktakeDetails");

            migrationBuilder.DropTable(
                name: "SupplierDebtHistories");

            migrationBuilder.DropTable(
                name: "TaxFilingConfirmations");

            migrationBuilder.DropTable(
                name: "TenantUsers");

            migrationBuilder.DropTable(
                name: "TransferDetails");

            migrationBuilder.DropTable(
                name: "TransferRequestDetails");

            migrationBuilder.DropTable(
                name: "TransferStatusHistories");

            migrationBuilder.DropTable(
                name: "VoucherCodes");

            migrationBuilder.DropTable(
                name: "WalletTransactions");

            migrationBuilder.DropTable(
                name: "Orders");

            migrationBuilder.DropTable(
                name: "ProductUnits");

            migrationBuilder.DropTable(
                name: "ProductionOrders");

            migrationBuilder.DropTable(
                name: "EmployeeSchedules");

            migrationBuilder.DropTable(
                name: "BranchStocks");

            migrationBuilder.DropTable(
                name: "Stocktakes");

            migrationBuilder.DropTable(
                name: "GoodsReceipts");

            migrationBuilder.DropTable(
                name: "HouseholdTaxSnapshots");

            migrationBuilder.DropTable(
                name: "Transfers");

            migrationBuilder.DropTable(
                name: "Promotions");

            migrationBuilder.DropTable(
                name: "Customers");

            migrationBuilder.DropTable(
                name: "ShiftZReports");

            migrationBuilder.DropTable(
                name: "Payslips");

            migrationBuilder.DropTable(
                name: "ShiftConfigs");

            migrationBuilder.DropTable(
                name: "Products");

            migrationBuilder.DropTable(
                name: "Suppliers");

            migrationBuilder.DropTable(
                name: "TransferRequests");

            migrationBuilder.DropTable(
                name: "CashbookEntries");

            migrationBuilder.DropTable(
                name: "Employees");

            migrationBuilder.DropTable(
                name: "Categories");

            migrationBuilder.DropTable(
                name: "Branches");

            migrationBuilder.DropTable(
                name: "Users");

            migrationBuilder.DropTable(
                name: "FinanceAccounts");

            migrationBuilder.DropTable(
                name: "Tenants");

            migrationBuilder.DropTable(
                name: "SubscriptionPlans");
        }
    }
}
