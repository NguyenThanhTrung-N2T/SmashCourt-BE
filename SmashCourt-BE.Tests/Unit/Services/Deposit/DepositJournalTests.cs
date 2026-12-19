using System.Globalization;
using Microsoft.Extensions.Logging;
using SmashCourt_BE.Models.Deposit;
using SmashCourt_BE.Models.Enums;
using SmashCourt_BE.Services.Deposit;
using SmashCourt_BE.Tests.TestData;

namespace SmashCourt_BE.Tests.Unit.Services.Deposit;

/// <summary>
/// DepositJournal: dòng "Nhật ký cọc" cho dashboard vận hành. Tên strategy rút gọn, kết quả và mức cọc viết cho người đọc,
/// không có dữ liệu khách; mọi dòng bắt đầu bằng đúng chuỗi dashboard lọc.
/// </summary>
[Trait("Category", TestCategories.Booking)]
[Trait("Category", TestCategories.Tadss)]
public class DepositJournalTests
{
    private static DepositDecision Decision(DepositBranch branch, decimal rate, decimal amount) => new(
        branch, null, rate, amount, null, null, null, null, [], LogLevel.None, null);

    [Theory]
    [InlineData("RiskAdjustedDecisionStrategy", "RiskAdjusted")]
    [InlineData("DefaultDecisionStrategy", "Default")]
    [InlineData("MockAlternativeDecisionStrategy", "MockAlternative")]
    [InlineData("SomethingElse", "SomethingElse")]       // không có hậu tố: giữ nguyên
    [InlineData("DecisionStrategy", "DecisionStrategy")] // chỉ có hậu tố: không rút thành chuỗi rỗng
    public void Strategy_DropsTheCommonSuffix(string name, string expected) =>
        Assert.Equal(expected, DepositJournal.Strategy(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Strategy_WhenThereIsNoDecision_SaysWhy(string? name) =>
        Assert.Equal("không có (cờ TADSS tắt hoặc TADSS lỗi)", DepositJournal.Strategy(name));

    [Theory]
    [InlineData(DepositBranch.TadssDeposit, "cọc theo TADSS")]
    [InlineData(DepositBranch.FullPaymentFallback, "dự phòng cọc 100 %")]
    [InlineData(DepositBranch.ConfirmWithoutOnlinePayment, "xác nhận, thu tại quầy")]
    [InlineData(DepositBranch.NeedApproval, "chờ Quản lý duyệt")]
    [InlineData(DepositBranch.Rejected, "từ chối đơn")]
    public void Outcome_HasAReadableTextForEveryBranch(DepositBranch branch, string expected) =>
        Assert.Equal(expected, DepositJournal.Outcome(branch));

    [Fact]
    public void Outcome_CoversEveryDefinedBranch()
    {
        foreach (var branch in Enum.GetValues<DepositBranch>())
            Assert.False(string.IsNullOrWhiteSpace(DepositJournal.Outcome(branch)));
    }

    [Fact]
    public void Outcome_WhenTheBranchIsUnknown_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => DepositJournal.Outcome((DepositBranch)99));

    [Theory]
    [InlineData(0.6, 120_000, "cọc 60 % (120.000 đ)")]
    [InlineData(0.375, 75_000, "cọc 37,5 % (75.000 đ)")]
    [InlineData(1, 228_000, "cọc 100 % (228.000 đ)")]
    [InlineData(0, 0, "cọc 0 % (0 đ)")]
    public void Deposit_PrintsPercentAndAmountTheVietnameseWay(double rate, double amount, string expected) =>
        Assert.Equal(expected, DepositJournal.Deposit((decimal)rate, (decimal)amount));

    [Theory]
    [InlineData("en-US")]
    [InlineData("")]      // văn hóa bất biến, như image không có dữ liệu vi-VN
    [InlineData("vi-VN")]
    public void Deposit_DoesNotDependOnTheMachineCulture(string culture)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);

            Assert.Equal("cọc 79,53 % (222.684 đ)", DepositJournal.Deposit(0.7953m, 222_684m));
            Assert.Equal("cọc 100 % (1.234.567 đ)", DepositJournal.Deposit(1m, 1_234_567m));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Theory]
    [InlineData(null, 1000.0)]
    [InlineData(0.3, null)]
    [InlineData(null, null)]
    public void Deposit_WhenRateOrAmountIsMissing_SaysNoOnlineDeposit(double? rate, double? amount) =>
        Assert.Equal("không thu cọc online", DepositJournal.Deposit((decimal?)rate, (decimal?)amount));

    [Theory]
    [InlineData(DepositBranch.TadssDeposit, "cọc 60 % (120.000 đ)")]
    [InlineData(DepositBranch.FullPaymentFallback, "cọc 60 % (120.000 đ)")]
    [InlineData(DepositBranch.ConfirmWithoutOnlinePayment, "không thu cọc online")]
    [InlineData(DepositBranch.NeedApproval, "không thu cọc online")]
    [InlineData(DepositBranch.Rejected, "không thu cọc online")]
    public void Deposit_OfADecision_OnlyShowsAnAmountWhenItIsCollectedOnline(DepositBranch branch, string expected) =>
        Assert.Equal(expected, DepositJournal.Deposit(Decision(branch, 0.6m, 120_000m)));

    [Fact]
    public void ApprovalAction_IsVietnamese()
    {
        Assert.Equal("duyệt", DepositJournal.ApprovalAction(true));
        Assert.Equal("từ chối", DepositJournal.ApprovalAction(false));
    }

    [Fact]
    public void Approver_UsesTheTrimmedNameOrFallsBackToTheId()
    {
        var actor = Guid.Parse("7b1d0000-0000-4000-8000-000000000001");
        Assert.Equal("Trần Quản Lý", DepositJournal.Approver("  Trần Quản Lý ", actor));
        Assert.Equal($"người dùng {actor}", DepositJournal.Approver(null, actor));
        Assert.Equal($"người dùng {actor}", DepositJournal.Approver(" ", actor));
    }

    [Fact]
    public void Templates_StartWithTheMarkerTheDashboardFiltersOn()
    {
        Assert.StartsWith(DepositJournal.Marker, DepositJournal.DecisionTemplate, StringComparison.Ordinal);
        Assert.StartsWith(DepositJournal.Marker, DepositJournal.ApprovalTemplate, StringComparison.Ordinal);
    }
}
