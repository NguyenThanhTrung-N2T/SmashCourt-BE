using SmashCourt_BE.Models.Enums;
using SmashCourt_BE.Models.Invariants;
using SmashCourt_BE.Models.ViewModels;
using SmashCourt_BE.Services.Invariants;
using SmashCourt_BE.Tests.TestData;

namespace SmashCourt_BE.Tests.Unit.Services.Invariants;

/// <summary>
/// BE-UT-15 (P6-68): luật sổ cái SC6-8…SC6-15 trên ảnh chụp dựng tay. Mỗi điều có ca vi phạm và ca hợp lệ; mọi điều đối chiếu theo từng
/// Payment bằng <c>PaymentId</c>. Cùng luật chạy trên PostgreSQL thật ở <c>BookingInvariantRepositoryLedgerTests</c> và sau mỗi test HTTP.
/// </summary>
[Trait("Category", TestCategories.Booking)]
[Trait("Catalog", "BE-UT-15")]
public sealed class BookingLedgerRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime CancelledAt = new(2026, 12, 4, 9, 0, 0, DateTimeKind.Utc);

    private static InvariantBookingRow Booking(
        BookingStatus status, BookingCancelReason? reason = BookingCancelReason.CUSTOMER_CANCELLED, decimal? percent = null,
        DateTime? cancelledAt = null) =>
        new(Guid.NewGuid(), status, null, reason, CancelSourceEnum.CUSTOMER, null, Guid.NewGuid(), "BK-LEDGER", cancelledAt ?? CancelledAt, percent);

    private static InvariantPaymentRow Pay(InvariantBookingRow b, decimal amount = 200_000m, PaymentTxStatus status = PaymentTxStatus.SUCCESS,
        decimal refunded = 0m) =>
        new(b.Id, Guid.NewGuid(), status, amount, refunded);

    private static InvariantRefundRow Refund(
        InvariantBookingRow b, InvariantPaymentRow p, decimal amount, decimal percent = 100m, RefundStatus status = RefundStatus.PENDING,
        DateTime? createdAt = null) =>
        new(b.Id, Guid.NewGuid(), p.PaymentId, status, amount, percent, createdAt ?? CancelledAt);

    private static InvariantEvaluation Run(InvariantBookingRow booking, InvariantPaymentRow[] payments, InvariantRefundRow[] refunds)
    {
        var snapshot = new BookingInvariantSnapshot(
            [booking.Id], [booking], new Dictionary<Guid, InvariantInvoiceRow>(), [], [], [], payments, refunds);
        return BookingInvariantRules.EvaluateAll(snapshot, Now);
    }

    private static InvariantViolation[] Violations(InvariantEvaluation e, string rule) => e.Violations.Where(v => v.Rule == rule).ToArray();

    private static void AssertClean(InvariantEvaluation e, string rule)
    {
        Assert.Empty(Violations(e, rule));
        Assert.DoesNotContain(e.Inconclusive, i => i.Rule == rule);
    }

    // ───────────────────────── SC6-8 ─────────────────────────

    [Fact]
    public void Sc6_8_PendingRefundOrder_WithOnePaymentRefundedAndOneNot_ReportsOnlyTheOneWithoutRefund()
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 100m);
        var p1 = Pay(b);
        var p2 = Pay(b);

        var result = Run(b, [p1, p2], [Refund(b, p1, 200_000m)]);

        var violation = Assert.Single(Violations(result, InvariantRules.CancelledPaymentHasRefund));
        Assert.Contains(p2.PaymentId.ToString(), violation.Detail);
        Assert.DoesNotContain(p1.PaymentId.ToString(), violation.Detail);
    }

    [Theory]
    [InlineData(BookingStatus.CANCELLED_REFUNDED, null)]
    [InlineData(BookingStatus.CANCELLED, BookingCancelReason.APPROVAL_REJECTED)]
    [InlineData(BookingStatus.CANCELLED, BookingCancelReason.PAYMENT_EXPIRED)]
    [InlineData(BookingStatus.CANCELLED, BookingCancelReason.APPROVAL_EXPIRED)]
    [InlineData(BookingStatus.CANCELLED, BookingCancelReason.POLICY_REJECTED)]
    [InlineData(BookingStatus.CANCELLED, BookingCancelReason.SYSTEM_CLEANUP)]
    public void Sc6_8_CancelledWithAPaymentButNoRefund_IsAViolation(BookingStatus status, BookingCancelReason? reason)
    {
        var b = Booking(status, reason ?? BookingCancelReason.CUSTOMER_CANCELLED, percent: 100m);

        var result = Run(b, [Pay(b)], []);

        Assert.Single(Violations(result, InvariantRules.CancelledPaymentHasRefund));
    }

    [Theory]
    [InlineData(BookingCancelReason.CUSTOMER_CANCELLED, 50)]
    [InlineData(BookingCancelReason.CUSTOMER_CANCELLED, 100)]
    [InlineData(BookingCancelReason.STAFF_CANCELLED, 20)]
    public void Sc6_8_CustomerOrStaffCancelWithPercentAboveZero_ButNoRefund_IsAViolation(BookingCancelReason reason, int percent)
    {
        var b = Booking(BookingStatus.CANCELLED, reason, percent);

        var result = Run(b, [Pay(b)], []);

        Assert.Single(Violations(result, InvariantRules.CancelledPaymentHasRefund));
    }

    [Theory]
    [InlineData(BookingCancelReason.CUSTOMER_CANCELLED)]
    [InlineData(BookingCancelReason.STAFF_CANCELLED)]
    public void Sc6_8_RecordedZeroPercent_NoRefundIsCorrect(BookingCancelReason reason)
    {
        var b = Booking(BookingStatus.CANCELLED, reason, percent: 0m);

        AssertClean(Run(b, [Pay(b)], []), InvariantRules.CancelledPaymentHasRefund);
    }

    [Fact]
    public void Sc6_8_EveryCollectedPaymentHasARefund_IsClean()
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 100m);
        var p1 = Pay(b);
        var p2 = Pay(b, 100_000m);

        var result = Run(b, [p1, p2], [Refund(b, p1, 200_000m), Refund(b, p2, 100_000m, status: RefundStatus.COMPLETED)]);

        AssertClean(result, InvariantRules.CancelledPaymentHasRefund);
    }

    [Fact]
    public void Sc6_8_CancelledOrderWithoutAnyCollectedPayment_IsClean()
    {
        // Khách hủy đơn chưa trả: hoàn 0 đ là đúng dù % là 100; Payment FAILED / PENDING không phải khoản thu
        var b = Booking(BookingStatus.CANCELLED, percent: 100m);

        var result = Run(b, [Pay(b, status: PaymentTxStatus.FAILED), Pay(b, status: PaymentTxStatus.PENDING)], []);

        AssertClean(result, InvariantRules.CancelledPaymentHasRefund);
    }

    [Fact]
    public void Sc6_8_CancelledBeforePhase6WithoutReason_IsNotChecked()
    {
        var b = Booking(BookingStatus.CANCELLED, reason: null);

        AssertClean(Run(b, [Pay(b)], []), InvariantRules.CancelledPaymentHasRefund);
    }

    [Fact]
    public void Sc6_8_CustomerCancelBeforeThePercentColumn_IsInconclusiveNotAViolationNorAPass()
    {
        var b = Booking(BookingStatus.CANCELLED, BookingCancelReason.CUSTOMER_CANCELLED, percent: null);

        var result = Run(b, [Pay(b)], []);

        Assert.Empty(Violations(result, InvariantRules.CancelledPaymentHasRefund));
        var item = Assert.Single(result.Inconclusive);
        Assert.Equal((InvariantRules.CancelledPaymentHasRefund, b.Id), (item.Rule, item.BookingId));
        Assert.Contains("cancel_refund_percent", item.Reason);
    }

    // ───────────────────────── SC6-9 ─────────────────────────

    [Fact]
    public void Sc6_9_RefundedOrderWithAPendingRefund_IsAViolation()
    {
        var b = Booking(BookingStatus.CANCELLED_REFUNDED, percent: 100m);
        var p = Pay(b, refunded: 200_000m);
        var done = Refund(b, p, 200_000m, status: RefundStatus.COMPLETED);
        var late = Refund(b, Pay(b), 200_000m);

        var result = Run(b, [p, Pay(b)], [done, late]);

        Assert.Single(Violations(result, InvariantRules.RefundedOrderHasNoPendingRefund));
    }

    [Fact]
    public void Sc6_9_RefundedOrderWithEveryRefundCompleted_IsClean()
    {
        var b = Booking(BookingStatus.CANCELLED_REFUNDED, percent: 100m);
        var p = Pay(b, refunded: 200_000m);

        AssertClean(Run(b, [p], [Refund(b, p, 200_000m, status: RefundStatus.COMPLETED)]), InvariantRules.RefundedOrderHasNoPendingRefund);
    }

    // ───────────────────────── SC6-10 ─────────────────────────

    [Theory]
    [InlineData(BookingStatus.PENDING)]
    [InlineData(BookingStatus.PENDING_APPROVAL)]
    public void Sc6_10_UnconfirmedOrderWithASuccessfulPayment_IsAViolation(BookingStatus status)
    {
        var b = Booking(status, reason: null);

        Assert.Single(Violations(Run(b, [Pay(b)], []), InvariantRules.UnconfirmedOrderHasNoPaidPayment));
    }

    [Theory]
    [InlineData(BookingStatus.PENDING, PaymentTxStatus.PENDING)]
    [InlineData(BookingStatus.PENDING, PaymentTxStatus.FAILED)]
    [InlineData(BookingStatus.PAID_ONLINE, PaymentTxStatus.SUCCESS)]
    public void Sc6_10_PendingPaymentOrConfirmedOrder_IsClean(BookingStatus status, PaymentTxStatus payment)
    {
        var b = Booking(status, reason: null);

        AssertClean(Run(b, [Pay(b, status: payment)], []), InvariantRules.UnconfirmedOrderHasNoPaidPayment);
    }

    // ───────────────────────── SC6-11 ─────────────────────────

    [Theory]
    [InlineData(RefundStatus.PENDING, PaymentTxStatus.FAILED)]
    [InlineData(RefundStatus.COMPLETED, PaymentTxStatus.PENDING)]
    public void Sc6_11_RefundOfAPaymentThatIsNotSuccess_IsAViolation(RefundStatus refund, PaymentTxStatus payment)
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 100m);
        var p = Pay(b, status: payment);

        Assert.Single(Violations(Run(b, [p], [Refund(b, p, 200_000m, status: refund)]), InvariantRules.RefundPointsToPaidPayment));
    }

    [Fact]
    public void Sc6_11_RefundOfASuccessfulPayment_IsClean()
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 100m);
        var p = Pay(b);

        AssertClean(Run(b, [p], [Refund(b, p, 200_000m)]), InvariantRules.RefundPointsToPaidPayment);
    }

    // ───────────────────────── SC6-12 ─────────────────────────

    [Theory]
    [InlineData(200_000, 100_000)] // ghi nhiều hơn tổng khoản xong
    [InlineData(0, 50_000)]        // có khoản xong mà chưa cộng
    public void Sc6_12_RefundedAmountDiffersFromCompletedRefunds_IsAViolation(int refundedAmount, int completedRefund)
    {
        var b = Booking(BookingStatus.CANCELLED_REFUNDED, percent: 100m);
        var p = Pay(b, refunded: refundedAmount);
        var refund = Refund(b, p, completedRefund, status: RefundStatus.COMPLETED);

        Assert.Single(Violations(Run(b, [p], [refund]), InvariantRules.RefundedAmountMatchesCompletedRefunds));
    }

    [Fact]
    public void Sc6_12_OnePaymentTwoCompletedRefunds_RefundedAmountMustBeTheSum()
    {
        var b = Booking(BookingStatus.CANCELLED_REFUNDED, percent: 100m);
        var p = Pay(b, 100_000m, refunded: 50_000m);

        var result = Run(b, [p], [
            Refund(b, p, 50_000m, 50m, RefundStatus.COMPLETED), Refund(b, p, 50_000m, 50m, RefundStatus.COMPLETED)]);

        Assert.Single(Violations(result, InvariantRules.RefundedAmountMatchesCompletedRefunds));
    }

    [Fact]
    public void Sc6_12_RefundedAmountEqualsTheCompletedRefunds_PendingOnesDoNotCount()
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 100m);
        var p = Pay(b, 100_000m, refunded: 40_000m);

        var result = Run(b, [p], [Refund(b, p, 40_000m, 40m, RefundStatus.COMPLETED), Refund(b, p, 60_000m, 60m)]);

        AssertClean(result, InvariantRules.RefundedAmountMatchesCompletedRefunds);
    }

    // ───────────────────────── SC6-13 ─────────────────────────

    [Fact]
    public void Sc6_13_RefundedAmountAbovePaid_IsAViolation()
    {
        var b = Booking(BookingStatus.CANCELLED_REFUNDED, percent: 100m);
        var p = Pay(b, refunded: 200_001m);

        Assert.Single(Violations(Run(b, [p], []), InvariantRules.RefundNotAbovePaid));
    }

    [Fact]
    public void Sc6_13_PendingPlusCompletedRefundsAbovePaid_IsAViolationEvenWhenNothingIsCompleted()
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 100m);
        var p = Pay(b);

        var result = Run(b, [p], [Refund(b, p, 120_000m, 60m), Refund(b, p, 100_000m, 50m)]);

        Assert.Single(Violations(result, InvariantRules.RefundNotAbovePaid));
    }

    [Fact]
    public void Sc6_13_RefundsAddingUpToExactlyThePaidAmount_AreClean()
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 100m);
        var p = Pay(b);

        AssertClean(Run(b, [p], [Refund(b, p, 100_000m, 50m), Refund(b, p, 100_000m, 50m)]), InvariantRules.RefundNotAbovePaid);
    }

    // ───────────────────────── SC6-14 ─────────────────────────

    [Fact]
    public void Sc6_14_PendingRefundOrderWithEveryRefundCompleted_IsAViolation()
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 100m);
        var p = Pay(b, refunded: 200_000m);

        Assert.Single(Violations(Run(b, [p], [Refund(b, p, 200_000m, status: RefundStatus.COMPLETED)]),
            InvariantRules.PendingRefundOrderHasPendingRefund));
    }

    [Fact]
    public void Sc6_14_PendingRefundOrderWithNoRefundAtAll_IsAViolation()
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 100m);

        Assert.Single(Violations(Run(b, [], []), InvariantRules.PendingRefundOrderHasPendingRefund));
    }

    [Fact]
    public void Sc6_14_PendingRefundOrderWithAPendingRefund_IsClean()
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 100m);
        var p = Pay(b);

        AssertClean(Run(b, [p], [Refund(b, p, 200_000m)]), InvariantRules.PendingRefundOrderHasPendingRefund);
    }

    // ───────────────────────── SC6-15 ─────────────────────────

    [Fact]
    public void Sc6_15_AmountDoesNotMatchThePercent_IsAViolation()
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 50m);
        var p = Pay(b);

        Assert.Single(Violations(Run(b, [p], [Refund(b, p, 99_000m, 50m)]), InvariantRules.RefundAmountMatchesPercent));
    }

    [Fact]
    public void Sc6_15_HalfDongRoundsUp_AfterTheRoundingFix()
    {
        // 6.077 × 50 % = 3.038,5: RoundVnd ⇒ 3.039. Khoản 3.038 tạo sau mốc P6-62 chỉ đúng với cách cũ nên sai
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 50m);
        var p = Pay(b, 6_077m);

        Assert.Single(Violations(Run(b, [p], [Refund(b, p, 3_038m, 50m)]), InvariantRules.RefundAmountMatchesPercent));
        AssertClean(Run(b, [p], [Refund(b, p, 3_039m, 50m)]), InvariantRules.RefundAmountMatchesPercent);
    }

    [Fact]
    public void Sc6_15_RefundCreatedBeforeTheRoundingFix_AlsoMatchesTheOldRoundToEven()
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 50m, cancelledAt: new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc));
        var p = Pay(b, 6_077m);
        var created = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);

        AssertClean(Run(b, [p], [Refund(b, p, 3_038m, 50m, createdAt: created)]), InvariantRules.RefundAmountMatchesPercent);
        AssertClean(Run(b, [p], [Refund(b, p, 3_039m, 50m, createdAt: created)]), InvariantRules.RefundAmountMatchesPercent);
    }

    [Fact]
    public void Sc6_15_NoGeneralTolerance_OneDongOffIsAViolation()
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 50m);
        var p = Pay(b, 6_077m);

        Assert.Single(Violations(Run(b, [p], [Refund(b, p, 3_040m, 50m)]), InvariantRules.RefundAmountMatchesPercent));
    }

    [Fact]
    public void Sc6_15_RefundCreatedAtCancelWithADifferentPercentFromTheOrder_IsAViolation()
    {
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 100m);
        var p = Pay(b);

        // Số tiền đúng với 50 % của chính nó nhưng lệnh hủy đã ghi vào đơn là 100 %
        Assert.Single(Violations(Run(b, [p], [Refund(b, p, 100_000m, 50m, createdAt: CancelledAt)]), InvariantRules.RefundAmountMatchesPercent));
    }

    [Fact]
    public void Sc6_15_LateIpnRefundOfFullAmount_IsNotComparedWithTheCancelPercent()
    {
        // IPN về sau hủy tạo khoản 100 % vào lúc khác cancelled_at; đơn hủy ở 50 %
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND, percent: 50m);
        var p1 = Pay(b);
        var p2 = Pay(b);

        var result = Run(b, [p1, p2], [
            Refund(b, p1, 100_000m, 50m, createdAt: CancelledAt),
            Refund(b, p2, 200_000m, 100m, createdAt: CancelledAt.AddHours(3))]);

        AssertClean(result, InvariantRules.RefundAmountMatchesPercent);
    }

    // ───────────────────────── Chung ─────────────────────────

    [Fact]
    public void EveryLedgerRule_HasATitleAndIsInTheDatabaseRules()
    {
        var rules = new[]
        {
            InvariantRules.CancelledPaymentHasRefund, InvariantRules.RefundedOrderHasNoPendingRefund, InvariantRules.UnconfirmedOrderHasNoPaidPayment,
            InvariantRules.RefundPointsToPaidPayment, InvariantRules.RefundedAmountMatchesCompletedRefunds, InvariantRules.RefundNotAbovePaid,
            InvariantRules.PendingRefundOrderHasPendingRefund, InvariantRules.RefundAmountMatchesPercent
        };

        Assert.Equal(["SC6-8", "SC6-9", "SC6-10", "SC6-11", "SC6-12", "SC6-13", "SC6-14", "SC6-15"], rules);
        Assert.All(rules, r =>
        {
            Assert.Contains(r, InvariantRules.DatabaseRules);
            Assert.NotEqual(r, InvariantRules.Title(r));
        });
    }

    [Fact]
    public void Violations_CarryTheBookingIdAndCodeAndAreSortedDeterministically()
    {
        var b = Booking(BookingStatus.CANCELLED_REFUNDED, percent: 100m);
        var p = Pay(b, refunded: 300_000m);
        var late = Refund(b, p, 200_000m);

        var first = Run(b, [p], [late]).Violations;
        var second = Run(b, [p], [late]).Violations;

        Assert.All(first, v => Assert.Equal((b.Id, "BK-LEDGER"), (v.BookingId, v.BookingCode)));
        Assert.Equal(first.Select(v => v.ToString()), second.Select(v => v.ToString()));
        Assert.Equal(first.Select(v => v.Rule).OrderBy(r => r, StringComparer.Ordinal), first.Select(v => v.Rule));
    }

    [Fact]
    public void SnapshotWithoutLedgerData_BehavesAsBefore()
    {
        // Snapshot dựng bằng bảy tham số của bản cũ (Payments / Refunds null) không sinh vi phạm sổ cái
        var b = Booking(BookingStatus.CANCELLED_PENDING_REFUND);
        var snapshot = new BookingInvariantSnapshot([b.Id], [b], new Dictionary<Guid, InvariantInvoiceRow>(), [], [], []);

        var result = BookingInvariantRules.EvaluateAll(snapshot, Now);

        // SC6-14 vẫn báo (đơn chờ hoàn mà không có khoản hoàn nào); không điều nào khác của sổ cái
        Assert.All(result.Violations, v => Assert.Equal(InvariantRules.PendingRefundOrderHasPendingRefund, v.Rule));
    }
}
