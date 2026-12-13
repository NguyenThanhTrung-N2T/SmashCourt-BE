using SmashCourt_BE.Integrations.Tadss.DTOs;
using SmashCourt_BE.Services.Deposit;
using SmashCourt_BE.Tests.TestData;

namespace SmashCourt_BE.Tests.Unit.Services.Deposit;

/// <summary>
/// DepositExplanationComposer: câu giải thích mức cọc bị nâng chỉ dựng từ số liệu của riskAssessment; ngày in theo giờ Việt Nam,
/// phần trăm in dấu phẩy, số lần còn lại chia ba ca (1, nhiều, hơn 50).
/// </summary>
[Trait("Category", TestCategories.Booking)]
[Trait("Category", TestCategories.Tadss)]
public class DepositExplanationComposerTests
{
    private static readonly DateTimeOffset LastAdverse = new(2026, 11, 3, 21, 0, 0, TimeSpan.FromHours(7));

    private static TadssRiskAssessmentDto Risk(
        decimal baseRate = 0.5m, int adverse = 1, DateTimeOffset? lastAdverseAt = null, bool withoutLastAdverse = false, int? completions = 4) => new()
    {
        BaseDepositRate = baseRate, RiskScore = 0.31m, AdverseCount = adverse, SettledCount = 14,
        LastAdverseAt = withoutLastAdverse ? null : lastAdverseAt ?? LastAdverse, CompletionsToBaseRate = completions
    };

    [Fact]
    public void Compose_WhenRiskAssessmentIsNull_ReturnsNull() =>
        Assert.Null(DepositExplanationComposer.Compose(null, 0.8m));

    [Fact]
    public void Compose_WhenTheDepositIsRaised_BuildsTheDocumentedSentence() =>
        Assert.Equal(
            "Cọc 80 % (mức thường 50 %) vì bạn có 1 lần không đến hoặc hủy sát giờ, gần nhất ngày 03/11/2026. Đến chơi đầy đủ thêm 4 lần nữa thì cọc về mức thường.",
            DepositExplanationComposer.Compose(Risk(), 0.8m));

    [Theory]
    [InlineData(2, "2 lần không đến hoặc hủy sát giờ")]
    [InlineData(7, "7 lần không đến hoặc hủy sát giờ")]
    public void Compose_PrintsTheAdverseCount(int adverse, string expected) =>
        Assert.Contains(expected, DepositExplanationComposer.Compose(Risk(adverse: adverse), 0.8m));

    [Theory]
    [InlineData(1, "thêm 1 lần nữa thì cọc về mức thường.")]
    [InlineData(2, "thêm 2 lần nữa thì cọc về mức thường.")]
    [InlineData(50, "thêm 50 lần nữa thì cọc về mức thường.")]
    [InlineData(null, "thêm hơn 50 lần nữa thì cọc về mức thường.")]
    public void Compose_CompletionsToBaseRate_CoversOneManyAndOverFifty(int? completions, string expectedTail)
    {
        var sentence = DepositExplanationComposer.Compose(Risk(completions: completions), 0.8m);

        Assert.EndsWith(expectedTail, sentence);
        Assert.Contains("Đến chơi đầy đủ ", sentence);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Compose_WhenNoCompletionsAreNeeded_OmitsTheSecondSentence(int completions)
    {
        var sentence = DepositExplanationComposer.Compose(Risk(completions: completions), 0.8m);

        Assert.Equal("Cọc 80 % (mức thường 50 %) vì bạn có 1 lần không đến hoặc hủy sát giờ, gần nhất ngày 03/11/2026.", sentence);
    }

    [Fact]
    public void Compose_WithoutLastAdverseAt_OmitsTheTimePhrase()
    {
        var sentence = DepositExplanationComposer.Compose(Risk(withoutLastAdverse: true), 0.8m);

        Assert.Equal(
            "Cọc 80 % (mức thường 50 %) vì bạn có 1 lần không đến hoặc hủy sát giờ. Đến chơi đầy đủ thêm 4 lần nữa thì cọc về mức thường.", sentence);
        Assert.DoesNotContain("gần nhất", sentence);
    }

    [Theory]
    // Ngày in theo giờ Việt Nam, không theo UTC: 23:30 giờ VN vẫn là ngày đó (16:30 UTC); 00:30 giờ VN sáng hôm sau là ngày sau (17:30 UTC hôm trước)
    [InlineData("2026-11-03T23:30:00+07:00", "03/11/2026")]
    [InlineData("2026-11-03T16:30:00+00:00", "03/11/2026")]
    [InlineData("2026-11-04T00:30:00+07:00", "04/11/2026")]
    [InlineData("2026-11-03T17:30:00+00:00", "04/11/2026")]
    [InlineData("2026-11-03T00:00:00+07:00", "03/11/2026")]
    [InlineData("2026-11-02T17:00:00+00:00", "03/11/2026")]
    [InlineData("2026-12-31T20:00:00-05:00", "01/01/2027")]
    [InlineData("2026-02-05T09:00:00+07:00", "05/02/2026")]
    public void Compose_PrintsTheLastAdverseDayInVietnamTime(string lastAdverseAt, string expectedDate)
    {
        var sentence = DepositExplanationComposer.Compose(Risk(lastAdverseAt: DateTimeOffset.Parse(lastAdverseAt)), 0.8m);

        Assert.Contains($"gần nhất ngày {expectedDate}.", sentence);
    }

    [Theory]
    [InlineData(0.8, 0.5, "Cọc 80 % (mức thường 50 %)")]
    [InlineData(0.5333, 0.3, "Cọc 53,33 % (mức thường 30 %)")]
    [InlineData(0.5335, 0.3, "Cọc 53,35 % (mức thường 30 %)")]
    [InlineData(0.53335, 0.3, "Cọc 53,34 % (mức thường 30 %)")]
    [InlineData(0.7, 0.35, "Cọc 70 % (mức thường 35 %)")]
    [InlineData(0.75, 0.3333, "Cọc 75 % (mức thường 33,33 %)")]
    [InlineData(1, 0.5, "Cọc 100 % (mức thường 50 %)")]
    [InlineData(0.505, 0.5, "Cọc 50,5 % (mức thường 50 %)")]
    public void Compose_PrintsPercentWithACommaAndAtMostTwoDecimals(double rate, double baseRate, string expectedHead)
    {
        var sentence = DepositExplanationComposer.Compose(Risk(baseRate: (decimal)baseRate), (decimal)rate);

        Assert.StartsWith(expectedHead, sentence);
        Assert.DoesNotContain(".", sentence!.Split(" vì ")[0]);
    }

    [Theory]
    [InlineData(0.5, 0.5)]
    [InlineData(0.4, 0.5)]
    [InlineData(0.3, 1)]
    [InlineData(0.50001, 0.5)]   // cùng "50 %" sau khi làm tròn
    [InlineData(0.50004, 0.5)]
    [InlineData(0.5, 0.50004)]
    [InlineData(0.80001, 0.8)]
    public void Compose_WhenTheDepositIsNotAboveTheBaseRate_ReturnsNull(double rate, double baseRate) =>
        Assert.Null(DepositExplanationComposer.Compose(Risk(baseRate: (decimal)baseRate), (decimal)rate));

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Compose_WhenThereIsNoAdverseEvent_ReturnsNull(int adverse) =>
        Assert.Null(DepositExplanationComposer.Compose(Risk(adverse: adverse), 0.8m));

    [Fact]
    public void Compose_IsStableForTheSameInput_AndDependsOnlyOnTheNumbers()
    {
        const string expected =
            "Cọc 80 % (mức thường 50 %) vì bạn có 1 lần không đến hoặc hủy sát giờ, gần nhất ngày 03/11/2026. Đến chơi đầy đủ thêm 4 lần nữa thì cọc về mức thường.";
        var risk = Risk();

        // Cùng đối tượng gọi lại, và một đối tượng khác cùng số liệu (riskScore, settledCount không ảnh hưởng câu)
        var other = Risk();
        other.RiskScore = 0.99m;
        other.SettledCount = 500;

        Assert.Equal(expected, DepositExplanationComposer.Compose(risk, 0.8m));
        Assert.Equal(expected, DepositExplanationComposer.Compose(risk, 0.8m));
        Assert.Equal(expected, DepositExplanationComposer.Compose(other, 0.8m));
    }

    // Lưới đầu vào tất định: mọi tổ hợp hợp lệ cho câu không rỗng, có cả hai tỷ lệ in đúng, không "cách đây" và không in số lẻ kiểu dấu chấm
    [Fact]
    public void Compose_AcrossAGridOfValidInputs_AlwaysYieldsAWellFormedFixedSentence()
    {
        var checkedCount = 0;
        foreach (var baseRate in new[] { 0.3m, 0.5m, 0.6667m })
        foreach (var rate in new[] { 0.5001m, 0.55m, 0.8m, 0.9999m, 1m })
        foreach (var adverse in new[] { 1, 2, 10 })
        foreach (int? completions in new int?[] { null, 1, 2, 50 })
        foreach (var withDate in new[] { true, false })
        {
            if (rate <= baseRate)
                continue;
            var sentence = DepositExplanationComposer.Compose(Risk(baseRate, adverse, withoutLastAdverse: !withDate, completions: completions), rate);

            Assert.NotNull(sentence);
            Assert.StartsWith("Cọc ", sentence);
            Assert.EndsWith("thì cọc về mức thường.", sentence);
            Assert.DoesNotContain("cách đây", sentence);
            Assert.Equal(withDate, sentence.Contains("gần nhất ngày "));
            Assert.DoesNotMatch(@"\d\.\d", sentence);
            checkedCount++;
        }
        Assert.True(checkedCount > 100);
    }
}
