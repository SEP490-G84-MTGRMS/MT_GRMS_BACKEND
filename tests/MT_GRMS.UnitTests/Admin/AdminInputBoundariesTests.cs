using System.Text.Json;
using MT_GRMS.Application.Admin.Dtos;
using MT_GRMS.Application.Admin.Validators;
using MT_GRMS.Domain.Exceptions;
using Xunit;

namespace MT_GRMS.UnitTests.Admin;

public class AdminInputBoundariesTests
{
    private static readonly CreatePlanRequest Plan = new("A", "Gói", null, 0, 0, null, null);
    private static readonly UpdatePlatformSettingRequest Settings = new(3, 7, 0, 0, "ACB", "Ngân hàng",
        "123456", "Chủ TK", "1900 6522", "owner@example.com", "Zalo OA", false, null, null);

    [Fact]
    public void Plan_CreateAndUpdate_EnforceTheSameBounds()
    {
        var create = new CreatePlanRequestValidator();
        var update = new UpdatePlanRequestValidator();
        Assert.False(create.Validate(Plan with { Code = new string('A', 51) }).IsValid);
        foreach (var (input, valid) in new[] {
            (Plan with { Code = new string('A', 50), Name = new string('N', 100), MonthlyPrice = 9999999999999999.99m }, true),
            (Plan with { Name = " A " }, false), (Plan with { Name = new string('a', 101) }, false),
            (Plan with { YearlyPrice = 0.001m }, false), (Plan with { MonthlyPrice = 10000000000000000m }, false),
            (Plan with { Quotas = new(BackupFrequency: "Other") }, false) })
        {
            Assert.Equal(valid, create.Validate(input).IsValid);
            Assert.Equal(valid, update.Validate(new UpdatePlanRequest(input.Name, null, input.MonthlyPrice, input.YearlyPrice, input.Quotas, null)).IsValid);
        }
    }

    [Fact]
    public void Json_MissingPriceOrStatusIsRejected_ExplicitZeroAndFalseAllowed()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CreatePlanRequest>("{}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UpdatePlanStatusRequest>("{}"));
        Assert.False(JsonSerializer.Deserialize<UpdatePlanStatusRequest>("""{"IsActive":false}""")!.IsActive);
        Assert.Equal(0m, JsonSerializer.Deserialize<CreatePlanRequest>(JsonSerializer.Serialize(Plan))!.MonthlyPrice);
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    [InlineData(500, true)]
    [InlineData(501, false)]
    public void TenantActions_EnforceReasonBounds(int length, bool valid)
    {
        var reason = new string('a', length);
        Assert.Equal(valid, new LockTenantRequestValidator().Validate(new LockTenantRequest("HARD", reason)).IsValid);
        Assert.Equal(valid, new ExtendGraceRequestValidator().Validate(new ExtendGraceRequest(7, reason)).IsValid);
    }

    [Fact]
    public void CreateTenant_ValidatesOwnerCredentialsAndOptionalFieldLimits()
    {
        var validator = new CreateTenantRequestValidator();
        var tenant = new CreateTenantRequest("21", "shop-21", "Nhật An", "owner@example.vn", "0912345678", "Aa12345!");
        Assert.True(validator.Validate(tenant).IsValid);
        foreach (var input in new[] { tenant with { Name = "X" }, tenant with { OwnerName = "An1" },
            tenant with { OwnerEmail = "a@b..c" }, tenant with { OwnerPhone = "091234567８" },
            tenant with { Password = "Aa12345 " }, tenant with { Subdomain = "-shop" },
            tenant with { Address = new string('a', 256) }, tenant with { City = new string('a', 101) },
            tenant with { TaxCode = new string('1', 51) } })
            Assert.False(validator.Validate(input).IsValid);
    }

    [Fact]
    public void PlatformSettings_EnforceBoundsAndFormats()
    {
        var validator = new UpdatePlatformSettingValidator();
        Assert.True(validator.Validate(Settings with { MaintenanceMessage = new string('a', 500) }).IsValid);
        foreach (var invalid in new[] { Settings with { MaintenanceMessage = new string('a', 501) },
            Settings with { SupportHotline = "ABCDEFGH" }, Settings with { MasterAccountName = " A " },
            Settings with { SupportEmail = "a@b..c" }, Settings with { BranchAddonPriceMonthly = 1.001m },
            Settings with { MasterAccountNumber = "12 34" }, Settings with { MasterBankCode = null! } })
            Assert.False(validator.Validate(invalid).IsValid);
    }
}
