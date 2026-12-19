using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;
using SmashCourt_BE.Models.Invariants;

namespace SmashCourt_BE.Tests.Integration.Invariants;

/// <summary>
/// BE-IT-20, luật sổ cái SC6-8…SC6-15 (P6-68) trên PostgreSQL thật: câu đọc mới lấy đủ Payment / khoản hoàn của từng đơn đúng <c>PaymentId</c>,
/// và mỗi trạng thái cuối mà bốn lỗi L1…L3b để lại (đơn nhiều Payment, khoản hoàn thiếu / còn chờ / trỏ nhầm Payment) bị đúng điều bắt.
/// Dữ liệu dựng thẳng trạng thái cuối của từng lỗi; hành vi tạo ra chúng đã được sửa và khóa bằng BE-IT-28…31.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Catalog", "BE-IT-20")]
public sealed class BookingInvariantCheckerLedgerTests(PostgreSqlIntegrationFixture fixture) : InvariantTestBase(fixture)
{
    // Sau mốc P6-62 nên khoản hoàn chỉ được làm tròn theo MoneyHelper.RoundVnd
    private static readonly DateTime AfterRoundingFix = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>Đơn đã hủy bởi khách / nhân viên với tỷ lệ hoàn đã ghi; <c>cancelled_at</c> = CreatedAt (NewBooking).</summary>
    private async Task<PendingOrder> SeedCancelledAsync(
        BookingStatus status, decimal? percent, BookingCancelReason reason = BookingCancelReason.CUSTOMER_CANCELLED)
    {
        var order = await SeedCancelledOrderAsync(status, withRefund: false);
        order.Booking.CancelReason = reason;
        order.Booking.CancelRefundPercent = percent;
        await DbContext.SaveChangesAsync();
        return order;
    }

    private async Task<Payment> AddPaymentAsync(PendingOrder order, PaymentTxStatus status = PaymentTxStatus.SUCCESS, decimal amount = 200_000m,
        decimal refunded = 0m)
    {
        var payment = TestDataSeeder.NewPayment(order.Invoice.Id, status, amount);
        payment.RefundedAmount = refunded;
        DbContext.Payments.Add(payment);
        await DbContext.SaveChangesAsync();
        return payment;
    }

    private async Task<Refund> AddRefundAsync(
        Payment payment, decimal amount, decimal percent = 100m, RefundStatus status = RefundStatus.PENDING, DateTime? createdAt = null)
    {
        var refund = TestDataSeeder.NewRefund(payment.Id, percent, amount);
        refund.Status = status;
        refund.CreatedAt = createdAt ?? AfterRoundingFix;
        DbContext.Refunds.Add(refund);
        await DbContext.SaveChangesAsync();
        return refund;
    }

    // ───────────────────────── Dữ liệu hợp lệ ─────────────────────────

    [Fact]
    public async Task ValidLedgers_HaveNoViolationAndNothingInconclusive()
    {
        // Hai Payment mỗi cái một khoản (một chờ, một xong), hoàn 50 %, hoàn 0 % đã ghi, đơn đã trả đủ
        var twoLinks = await SeedCancelledAsync(BookingStatus.CANCELLED_PENDING_REFUND, 100m);
        var a = await AddPaymentAsync(twoLinks);
        var b = await AddPaymentAsync(twoLinks, refunded: 200_000m);
        await AddRefundAsync(a, 200_000m);
        await AddRefundAsync(b, 200_000m, status: RefundStatus.COMPLETED);
        var half = await SeedCancelledAsync(BookingStatus.CANCELLED_PENDING_REFUND, 50m);
        await AddRefundAsync(await AddPaymentAsync(half), 100_000m, 50m);
        var zero = await SeedCancelledAsync(BookingStatus.CANCELLED, 0m, BookingCancelReason.STAFF_CANCELLED);
        await AddPaymentAsync(zero);
        var done = await SeedCancelledAsync(BookingStatus.CANCELLED_REFUNDED, 100m);
        await AddRefundAsync(await AddPaymentAsync(done, refunded: 200_000m), 200_000m, status: RefundStatus.COMPLETED);
        var paid = await SeedDepositOrderAsync(BookingStatus.PAID_ONLINE, 200_000m, (PaymentTxStatus.SUCCESS, 200_000m));

        var ids = new[] { twoLinks.Booking.Id, half.Booking.Id, zero.Booking.Id, done.Booking.Id, paid.Booking.Id };
        var result = await BookingInvariantChecker.CheckFullAsync(DbContext, BookingScope.Of(ids), Now);

        AssertNone(result.Violations);
        Assert.Empty(result.Inconclusive);
    }

    // ───────────────────────── Trạng thái cuối của từng lỗi ─────────────────────────

    [Fact]
    public async Task L2_OneOfTwoCollectedPaymentsHasNoRefund_Sc68ReportsThatPayment()
    {
        // Thu 400.000 đ (hai Payment), chỉ hoàn 200.000 đ cho Payment đầu: đúng trạng thái cuối của L2
        var order = await SeedCancelledAsync(BookingStatus.CANCELLED_PENDING_REFUND, 100m);
        var refunded = await AddPaymentAsync(order);
        var missed = await AddPaymentAsync(order);
        await AddRefundAsync(refunded, 200_000m);

        var violations = await CheckAsync(order.Booking.Id);

        AssertOnly(violations, InvariantRules.CancelledPaymentHasRefund, order.Booking.Id);
        Assert.Contains(missed.Id.ToString(), violations.Single().Detail);
        Assert.DoesNotContain(refunded.Id.ToString(), violations.Single().Detail);
    }

    [Fact]
    public async Task L3_RefundedOrderStillHasAPendingRefund_Sc69()
    {
        var order = await SeedCancelledAsync(BookingStatus.CANCELLED_REFUNDED, 100m);
        var first = await AddPaymentAsync(order, refunded: 200_000m);
        var late = await AddPaymentAsync(order);
        await AddRefundAsync(first, 200_000m, status: RefundStatus.COMPLETED);
        await AddRefundAsync(late, 200_000m);

        AssertOnly(await CheckAsync(order.Booking.Id), InvariantRules.RefundedOrderHasNoPendingRefund, order.Booking.Id);
    }

    [Fact]
    public async Task L3b_RefundOfAPaymentOverwrittenToFailed_Sc611()
    {
        // Payment bị ghi đè về FAILED mà vẫn có khoản hoàn đã xong và refunded_amount
        var order = await SeedCancelledAsync(BookingStatus.CANCELLED_REFUNDED, 100m);
        var payment = await AddPaymentAsync(order, PaymentTxStatus.FAILED, refunded: 200_000m);
        await AddRefundAsync(payment, 200_000m, status: RefundStatus.COMPLETED);

        AssertOnly(await CheckAsync(order.Booking.Id), InvariantRules.RefundPointsToPaidPayment, order.Booking.Id);
    }

    [Theory]
    [InlineData(BookingStatus.PENDING)]
    [InlineData(BookingStatus.PENDING_APPROVAL)]
    public async Task L1_UnconfirmedOrderWithASuccessfulPayment_Sc610(BookingStatus status)
    {
        var order = await SeedOrderAsync(status);
        await AddPaymentAsync(order);

        // PENDING_APPROVAL không có hold_deadline bắt buộc; PENDING thì có do SeedOrderAsync
        AssertOnly(await CheckAsync(order.Booking.Id), InvariantRules.UnconfirmedOrderHasNoPaidPayment, order.Booking.Id);
    }

    // ───────────────────────── Luật về số tiền ─────────────────────────

    [Fact]
    public async Task Sc612_RefundedAmountDiffersFromTheCompletedRefunds()
    {
        var order = await SeedCancelledAsync(BookingStatus.CANCELLED_REFUNDED, 100m);
        var payment = await AddPaymentAsync(order, refunded: 100_000m);
        await AddRefundAsync(payment, 200_000m, status: RefundStatus.COMPLETED);

        AssertOnly(await CheckAsync(order.Booking.Id), InvariantRules.RefundedAmountMatchesCompletedRefunds, order.Booking.Id);
    }

    [Fact]
    public async Task Sc612_OnePaymentWithTwoCompletedRefunds_MustBeAddedUp()
    {
        var order = await SeedCancelledAsync(BookingStatus.CANCELLED_REFUNDED, 50m);
        var payment = await AddPaymentAsync(order, refunded: 100_000m);
        await AddRefundAsync(payment, 100_000m, 50m, RefundStatus.COMPLETED);
        await AddRefundAsync(payment, 100_000m, 50m, RefundStatus.COMPLETED);

        // refunded_amount 100.000 nhưng hai khoản xong cộng 200.000 (chỉ một khoản được cộng)
        AssertOnly(await CheckAsync(order.Booking.Id), InvariantRules.RefundedAmountMatchesCompletedRefunds, order.Booking.Id);
    }

    [Fact]
    public async Task Sc613_PendingRefundsAddUpAboveTheCollectedAmount()
    {
        var order = await SeedCancelledAsync(BookingStatus.CANCELLED_PENDING_REFUND, 75m);
        var payment = await AddPaymentAsync(order);
        await AddRefundAsync(payment, 150_000m, 75m);
        await AddRefundAsync(payment, 100_000m, 50m);

        AssertOnly(await CheckAsync(order.Booking.Id), InvariantRules.RefundNotAbovePaid, order.Booking.Id);
    }

    [Fact]
    public async Task Sc614_PendingRefundOrderWhoseRefundsAreAllCompleted()
    {
        var order = await SeedCancelledAsync(BookingStatus.CANCELLED_PENDING_REFUND, 100m);
        var payment = await AddPaymentAsync(order, refunded: 200_000m);
        await AddRefundAsync(payment, 200_000m, status: RefundStatus.COMPLETED);

        AssertOnly(await CheckAsync(order.Booking.Id), InvariantRules.PendingRefundOrderHasPendingRefund, order.Booking.Id);
    }

    [Fact]
    public async Task Sc615_RefundAmountDoesNotMatchItsPercent()
    {
        var order = await SeedCancelledAsync(BookingStatus.CANCELLED_PENDING_REFUND, 50m);
        var payment = await AddPaymentAsync(order);
        await AddRefundAsync(payment, 99_000m, 50m, createdAt: order.Booking.CancelledAt);

        AssertOnly(await CheckAsync(order.Booking.Id), InvariantRules.RefundAmountMatchesPercent, order.Booking.Id);
    }

    [Fact]
    public async Task Sc615_HalfDongRoundsUp_AndTheCancelPercentRecordedOnTheOrderIsUsed()
    {
        var order = await SeedCancelledAsync(BookingStatus.CANCELLED_PENDING_REFUND, 50m);
        var payment = await AddPaymentAsync(order, amount: 6_077m);
        await AddRefundAsync(payment, 3_039m, 50m, createdAt: order.Booking.CancelledAt);

        AssertNone(await CheckAsync(order.Booking.Id));

        // Khoản tạo lúc hủy mang tỷ lệ khác với tỷ lệ lệnh hủy đã ghi vào đơn
        var other = await SeedCancelledAsync(BookingStatus.CANCELLED_PENDING_REFUND, 100m);
        var otherPayment = await AddPaymentAsync(other);
        await AddRefundAsync(otherPayment, 100_000m, 50m, createdAt: other.Booking.CancelledAt);
        AssertOnly(await CheckAsync(other.Booking.Id), InvariantRules.RefundAmountMatchesPercent, other.Booking.Id);
    }

    // ───────────────────────── Không kết luận được (D7) ─────────────────────────

    [Fact]
    public async Task CustomerCancelBeforeThePercentColumn_IsInconclusive_AndCountsAsAnErrorInHttpTests()
    {
        var order = await SeedCancelledAsync(BookingStatus.CANCELLED, percent: null);
        await AddPaymentAsync(order);

        var full = await BookingInvariantChecker.CheckFullAsync(DbContext, BookingScope.Of(order.Booking.Id), Now);

        AssertNone(full.Violations);
        var item = Assert.Single(full.Inconclusive);
        Assert.Equal((InvariantRules.CancelledPaymentHasRefund, order.Booking.Id), (item.Rule, item.BookingId));
        // Bộ kiểm sau mỗi test HTTP coi mục này là lỗi
        var asTestError = await CheckAsync(order.Booking.Id);
        AssertOnly(asTestError, InvariantRules.CancelledPaymentHasRefund, order.Booking.Id);
        Assert.Contains("KHÔNG KẾT LUẬN ĐƯỢC", asTestError.Single().Detail);
    }
}
