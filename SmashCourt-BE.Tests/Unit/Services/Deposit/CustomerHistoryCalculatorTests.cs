using SmashCourt_BE.Models.Deposit;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Services.Cancellation;
using SmashCourt_BE.Services.Deposit;
using SmashCourt_BE.Tests.TestData;
using SmashCourt_BE.Helpers;
using SmashCourt_BE.Models.Enums;
using SmashCourt_BE.Models.ViewModels;

namespace SmashCourt_BE.Tests.Unit.Services.Deposit;

/// <summary>BE-UT-09 (phần lịch sử): đếm lịch sử khách theo lý do hủy (spec Phase 6, 4.4.1) và các sự kiện có ngày gửi TADSS.</summary>
[Trait("Category", TestCategories.Booking)]
[Trait("Category", TestCategories.Tadss)]
[Trait("Catalog", "BE-UT-09")]
public class CustomerHistoryCalculatorTests
{
    private static readonly DateOnly PlayDate = new(2026, 10, 10);
    private static readonly TimeOnly PlayEnd = new(20, 0);
    // Thời điểm tạo booking đang xét: sau mọi mốc kết thúc trong các test thường
    private static readonly DateTime RequestedAt = new(2026, 10, 20, 3, 0, 0, DateTimeKind.Utc);

    private static CustomerHistoryEntry Played(BookingStatus status, DateOnly? date = null, TimeOnly? end = null) =>
        new(Guid.NewGuid(), status, null, null, date ?? PlayDate, end ?? PlayEnd, false, null);

    private static CustomerHistoryEntry Cancelled(
        BookingCancelReason? reason,
        bool paid = false,
        decimal? maxRefundPercent = null,
        DateTime? cancelledAt = null,
        BookingStatus status = BookingStatus.CANCELLED) =>
        new(Guid.NewGuid(), status, reason, cancelledAt ?? RequestedAt.AddDays(-1), PlayDate, PlayEnd, paid, maxRefundPercent);

    private static CustomerHistorySummary Calculate(params CustomerHistoryEntry[] entries) =>
        CustomerHistoryCalculator.Calculate(entries, RequestedAt);

    // Chỉ so số đếm; sự kiện được kiểm ở phần "Sự kiện có ngày"
    private static CustomerHistorySummary CountsOf(CustomerHistorySummary summary) => summary with { Events = [] };

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 0)]
    public void Calculate_WhenCancelledAtIsLocalTime_ComparesTheSameInstantAsUtc(int offsetSeconds, int expectedCount)
    {
        // Giá trị Kind = Local (không đến từ Npgsql nhưng có thể do code khác dựng) đổi về UTC theo đúng thời điểm, bất kể múi giờ máy
        var cancelledAt = RequestedAt.ToLocalTime().AddSeconds(offsetSeconds);

        var summary = Calculate(Cancelled(BookingCancelReason.CUSTOMER_CANCELLED, cancelledAt: cancelledAt));

        Assert.Equal(DateTimeKind.Local, cancelledAt.Kind);
        Assert.Equal(expectedCount, summary.CancelledCount);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 0)]
    public void Calculate_WhenCancelledAtIsUnspecified_IsReadAsUtcNotMachineTime(int offsetSeconds, int expectedCount)
    {
        var cancelledAt = DateTime.SpecifyKind(RequestedAt, DateTimeKind.Unspecified).AddSeconds(offsetSeconds);

        var summary = Calculate(Cancelled(BookingCancelReason.CUSTOMER_CANCELLED, cancelledAt: cancelledAt));

        Assert.Equal(expectedCount, summary.CancelledCount);
    }

    [Fact]
    public void Calculate_WhenNoEntries_ReturnsZerosAndNoLastCompleted()
    {
        var summary = Calculate();

        Assert.Equal(new CustomerHistorySummary(0, 0, 0, 0, 0, null, []), summary);
    }

    [Fact]
    public void Calculate_WhenCompletedAndNoShow_CountsEachInItsOwnBucket()
    {
        var summary = Calculate(
            Played(BookingStatus.COMPLETED),
            Played(BookingStatus.COMPLETED, PlayDate.AddDays(1)),
            Played(BookingStatus.NO_SHOW, PlayDate.AddDays(2)));

        Assert.Equal(2, summary.CompletedCount);
        Assert.Equal(1, summary.NoShowCount);
        Assert.Equal(0, summary.CancelledCount);
    }

    [Fact]
    public void Calculate_WhenSeveralCompleted_LastCompletedIsLatestPlayEndInUtc()
    {
        var summary = Calculate(
            Played(BookingStatus.COMPLETED, new DateOnly(2026, 10, 5), new TimeOnly(21, 0)),
            Played(BookingStatus.COMPLETED, new DateOnly(2026, 10, 12), new TimeOnly(18, 30)),
            Played(BookingStatus.COMPLETED, new DateOnly(2026, 10, 8), new TimeOnly(22, 0)));

        Assert.Equal(new DateTime(2026, 10, 12, 11, 30, 0, DateTimeKind.Utc), summary.LastCompletedAtUtc); // 18:30 VN = 11:30Z
        Assert.Equal(DateTimeKind.Utc, summary.LastCompletedAtUtc!.Value.Kind);
    }

    [Fact]
    public void Calculate_WhenOnlyNoShow_LastCompletedIsNull()
    {
        var summary = Calculate(Played(BookingStatus.NO_SHOW));

        Assert.Null(summary.LastCompletedAtUtc);
    }

    [Theory]
    [InlineData(BookingStatus.PENDING)]
    [InlineData(BookingStatus.PENDING_APPROVAL)]
    [InlineData(BookingStatus.PAID_ONLINE)]
    [InlineData(BookingStatus.CONFIRMED)]
    [InlineData(BookingStatus.IN_PROGRESS)]
    public void Calculate_WhenBookingIsStillOpen_IsNotCounted(BookingStatus status)
    {
        var summary = Calculate(Played(status));

        Assert.Equal(new CustomerHistorySummary(0, 0, 0, 0, 0, null, []), summary);
    }

    [Fact]
    public void Calculate_WhenCompletedBookingHasNoCourt_IsNotCounted()
    {
        var summary = Calculate(new CustomerHistoryEntry(Guid.NewGuid(), BookingStatus.COMPLETED, null, null, null, null, false, null));

        Assert.Equal(0, summary.CompletedCount);
    }

    // ── Ranh giới "kết thúc trước booking đang xét" ──────────────────────────────

    [Fact]
    public void Calculate_WhenPlayEndsExactlyAtRequestedAt_IsNotCounted()
    {
        var requestedAt = DateTimeHelper.ToUtcFromVietnam(PlayDate, PlayEnd);

        var summary = CustomerHistoryCalculator.Calculate([Played(BookingStatus.COMPLETED)], requestedAt);

        Assert.Equal(0, summary.CompletedCount);
        Assert.Null(summary.LastCompletedAtUtc);
    }

    [Fact]
    public void Calculate_WhenPlayEndedOneSecondBeforeRequestedAt_IsCounted()
    {
        var requestedAt = DateTimeHelper.ToUtcFromVietnam(PlayDate, PlayEnd).AddSeconds(1);

        var summary = CustomerHistoryCalculator.Calculate([Played(BookingStatus.NO_SHOW)], requestedAt);

        Assert.Equal(1, summary.NoShowCount);
    }

    [Fact]
    public void Calculate_WhenPlayEndsAfterRequestedAt_IsNotCounted()
    {
        var summary = CustomerHistoryCalculator.Calculate(
            [Played(BookingStatus.COMPLETED, new DateOnly(2026, 10, 25))], RequestedAt);

        Assert.Equal(0, summary.CompletedCount);
    }

    [Fact]
    public void Calculate_WhenPlayEndedBeforeVietnamMidnightAndRequestedJustAfter_IsCounted()
    {
        // Đơn tạo 00:05 VN ngày 11/10 (17:05Z ngày 10/10): đơn chơi xong 23:59 VN ngày 10/10 thì tính, 00:15 VN ngày 11/10 thì chưa
        var requestedAt = DateTimeHelper.ToUtcFromVietnam(new DateOnly(2026, 10, 11), new TimeOnly(0, 5));

        var summary = CustomerHistoryCalculator.Calculate(
            [
                Played(BookingStatus.COMPLETED, new DateOnly(2026, 10, 10), new TimeOnly(23, 59)),
                Played(BookingStatus.COMPLETED, new DateOnly(2026, 10, 11), new TimeOnly(0, 15))
            ],
            requestedAt);

        Assert.Equal(1, summary.CompletedCount);
        Assert.Equal(new DateTime(2026, 10, 10, 16, 59, 0, DateTimeKind.Utc), summary.LastCompletedAtUtc);
    }

    [Fact]
    public void Calculate_WhenCancelledAtEqualsRequestedAt_IsNotCounted()
    {
        var summary = Calculate(Cancelled(BookingCancelReason.PAYMENT_EXPIRED, cancelledAt: RequestedAt));

        Assert.Equal(0, summary.PaymentExpiredCount);
    }

    [Fact]
    public void Calculate_WhenCancelledJustBeforeRequestedAt_IsCounted()
    {
        var summary = Calculate(Cancelled(BookingCancelReason.PAYMENT_EXPIRED, cancelledAt: RequestedAt.AddTicks(-10)));

        Assert.Equal(1, summary.PaymentExpiredCount);
    }

    [Fact]
    public void Calculate_WhenCancelledAfterRequestedAt_IsNotCounted()
    {
        var summary = Calculate(Cancelled(BookingCancelReason.CUSTOMER_CANCELLED, cancelledAt: RequestedAt.AddMinutes(1)));

        Assert.Equal(0, summary.CancelledCount + summary.LateCancelledCount);
    }

    [Fact]
    public void Calculate_WhenCancelledWithoutCancelledAt_IsNotCounted()
    {
        var entry = Cancelled(BookingCancelReason.PAYMENT_EXPIRED) with { CancelledAt = null };

        Assert.Equal(0, Calculate(entry).PaymentExpiredCount);
    }

    // ── Lý do hủy ────────────────────────────────────────────────────────────────

    [Fact]
    public void Calculate_WhenPaymentExpired_CountsOnlyPaymentExpired()
    {
        var summary = Calculate(Cancelled(BookingCancelReason.PAYMENT_EXPIRED));

        Assert.Equal(new CustomerHistorySummary(0, 0, 0, 0, 1, null, []), CountsOf(summary));
    }

    // B1 (6A-5): lý do do job hết hạn ghi quyết định đơn có vào paymentExpiredCount gửi TADSS hay không.
    // Đơn đã có mức cọc (kể cả Quản lý vừa duyệt mà khách chưa bấm thanh toán) là lỗi của khách; chỉ đơn BE dừng giữa hai transaction thì không
    [Theory]
    [InlineData(DepositSource.MANAGER, 0, 1)]
    [InlineData(DepositSource.TADSS, 1, 1)]
    [InlineData(DepositSource.FULL_PAYMENT_FALLBACK, 1, 1)]
    [InlineData(null, 1, 1)]
    [InlineData(null, 0, 0)]
    public void Calculate_OrderExpiredByJob_CountedOnlyWhenTheCustomerCouldHavePaid(
        DepositSource? depositSource, int paymentCount, int expectedPaymentExpired)
    {
        var invoice = new Invoice { DepositSource = depositSource };
        for (var i = 0; i < paymentCount; i++)
            invoice.Payments.Add(new Payment { Status = PaymentTxStatus.FAILED });

        var summary = Calculate(Cancelled(CancellationPolicy.PaymentExpiryReason(invoice)));

        Assert.Equal(new CustomerHistorySummary(0, 0, 0, 0, expectedPaymentExpired, null, []), CountsOf(summary));
    }

    [Theory]
    [InlineData(BookingCancelReason.APPROVAL_EXPIRED)]
    [InlineData(BookingCancelReason.APPROVAL_REJECTED)]
    [InlineData(BookingCancelReason.POLICY_REJECTED)]
    [InlineData(BookingCancelReason.STAFF_CANCELLED)]
    [InlineData(BookingCancelReason.SYSTEM_CLEANUP)]
    [InlineData(null)]
    public void Calculate_WhenCancelReasonIsNotCustomerFault_IsNotCountedAnywhere(BookingCancelReason? reason)
    {
        var summary = Calculate(Cancelled(reason, paid: true, maxRefundPercent: 0m));

        Assert.Equal(new CustomerHistorySummary(0, 0, 0, 0, 0, null, []), summary);
    }

    [Fact]
    public void Calculate_WhenCustomerCancelsUnpaidBooking_CountsAsCancelled()
    {
        var summary = Calculate(Cancelled(BookingCancelReason.CUSTOMER_CANCELLED, paid: false));

        Assert.Equal(1, summary.CancelledCount);
        Assert.Equal(0, summary.LateCancelledCount);
    }

    [Theory]
    [InlineData(null, 1)] // đã trả nhưng chưa có bản ghi hoàn = hoàn 0 %
    [InlineData(0.0, 1)]
    [InlineData(50.0, 1)]
    [InlineData(99.99, 1)]
    [InlineData(100.0, 0)]
    public void Calculate_WhenCustomerCancelsPaidBooking_IsLateOnlyBelowFullRefund(double? refundPercent, int expectedLate)
    {
        var percent = refundPercent == null ? (decimal?)null : (decimal)refundPercent.Value;

        var summary = Calculate(Cancelled(BookingCancelReason.CUSTOMER_CANCELLED, paid: true, maxRefundPercent: percent));

        Assert.Equal(expectedLate, summary.LateCancelledCount);
        Assert.Equal(1 - expectedLate, summary.CancelledCount);
    }

    [Theory]
    [InlineData(BookingStatus.CANCELLED)]
    [InlineData(BookingStatus.CANCELLED_PENDING_REFUND)]
    [InlineData(BookingStatus.CANCELLED_REFUNDED)]
    public void Calculate_WhenAnyCancelledStatus_IsClassifiedByCancelReason(BookingStatus status)
    {
        var summary = Calculate(Cancelled(BookingCancelReason.PAYMENT_EXPIRED, status: status));

        Assert.Equal(1, summary.PaymentExpiredCount);
    }

    [Fact]
    public void Calculate_WhenMixedHistory_CountsEachBucketIndependently()
    {
        var summary = Calculate(
            Played(BookingStatus.COMPLETED),
            Played(BookingStatus.NO_SHOW, PlayDate.AddDays(1)),
            Cancelled(BookingCancelReason.CUSTOMER_CANCELLED),
            Cancelled(BookingCancelReason.CUSTOMER_CANCELLED, paid: true, maxRefundPercent: 50m),
            Cancelled(BookingCancelReason.PAYMENT_EXPIRED),
            Cancelled(BookingCancelReason.PAYMENT_EXPIRED),
            Cancelled(BookingCancelReason.APPROVAL_EXPIRED),
            Cancelled(BookingCancelReason.STAFF_CANCELLED));

        Assert.Equal(1, summary.CompletedCount);
        Assert.Equal(1, summary.NoShowCount);
        Assert.Equal(1, summary.CancelledCount);
        Assert.Equal(1, summary.LateCancelledCount);
        Assert.Equal(2, summary.PaymentExpiredCount);
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void Calculate_WhenRequestedAtIsNotUtc_Throws(DateTimeKind kind)
    {
        var requestedAt = DateTime.SpecifyKind(RequestedAt, kind);

        Assert.Throws<ArgumentException>(() => CustomerHistoryCalculator.Calculate([], requestedAt));
    }

    // ── Sự kiện có ngày ──────────────────────────────────────────────────────────

    private static CustomerHistoryEntry PlayedBy(Guid id, BookingStatus status, DateOnly date, TimeOnly end) =>
        new(id, status, null, null, date, end, false, null);

    private static CustomerHistoryEntry CancelledBy(
        Guid id, BookingCancelReason? reason, DateTime cancelledAt, bool paid = false, decimal? maxRefundPercent = null) =>
        new(id, BookingStatus.CANCELLED, reason, cancelledAt, PlayDate, PlayEnd, paid, maxRefundPercent);

    private static int CounterOf(CustomerHistorySummary summary, CustomerHistoryEventType type) => type switch
    {
        CustomerHistoryEventType.COMPLETED => summary.CompletedCount,
        CustomerHistoryEventType.NO_SHOW => summary.NoShowCount,
        CustomerHistoryEventType.LATE_CANCELLED => summary.LateCancelledCount,
        CustomerHistoryEventType.CANCELLED => summary.CancelledCount,
        _ => summary.PaymentExpiredCount
    };

    [Fact]
    public void Calculate_WhenEachKindOfCountedBooking_ProducesOneEventAtTheRightInstant()
    {
        var completed = Guid.NewGuid();
        var noShow = Guid.NewGuid();
        var expired = Guid.NewGuid();
        var unpaid = Guid.NewGuid();
        var fullRefund = Guid.NewGuid();
        var halfRefund = Guid.NewGuid();
        var cancelledAt = new DateTime(2026, 10, 15, 4, 30, 0, DateTimeKind.Utc).AddTicks(1230);

        var summary = Calculate(
            PlayedBy(completed, BookingStatus.COMPLETED, new DateOnly(2026, 10, 1), new TimeOnly(20, 0)),
            PlayedBy(noShow, BookingStatus.NO_SHOW, new DateOnly(2026, 10, 2), new TimeOnly(21, 30)),
            CancelledBy(expired, BookingCancelReason.PAYMENT_EXPIRED, cancelledAt),
            CancelledBy(unpaid, BookingCancelReason.CUSTOMER_CANCELLED, cancelledAt.AddHours(1)),
            CancelledBy(fullRefund, BookingCancelReason.CUSTOMER_CANCELLED, cancelledAt.AddHours(2), paid: true, maxRefundPercent: 100m),
            CancelledBy(halfRefund, BookingCancelReason.CUSTOMER_CANCELLED, cancelledAt.AddHours(3), paid: true, maxRefundPercent: 50m));

        Assert.Equal(
            [
                new CustomerHistoryEvent(CustomerHistoryEventType.LATE_CANCELLED, cancelledAt.AddHours(3), halfRefund),
                new CustomerHistoryEvent(CustomerHistoryEventType.CANCELLED, cancelledAt.AddHours(2), fullRefund),
                new CustomerHistoryEvent(CustomerHistoryEventType.CANCELLED, cancelledAt.AddHours(1), unpaid),
                new CustomerHistoryEvent(CustomerHistoryEventType.PAYMENT_EXPIRED, cancelledAt, expired),
                new CustomerHistoryEvent(CustomerHistoryEventType.NO_SHOW, new DateTime(2026, 10, 2, 14, 30, 0, DateTimeKind.Utc), noShow),
                new CustomerHistoryEvent(CustomerHistoryEventType.COMPLETED, new DateTime(2026, 10, 1, 13, 0, 0, DateTimeKind.Utc), completed)
            ],
            summary.Events);
        Assert.All(summary.Events, item => Assert.Equal(DateTimeKind.Utc, item.OccurredAtUtc.Kind));
    }

    [Theory]
    [InlineData(BookingCancelReason.APPROVAL_EXPIRED)]
    [InlineData(BookingCancelReason.APPROVAL_REJECTED)]
    [InlineData(BookingCancelReason.POLICY_REJECTED)]
    [InlineData(BookingCancelReason.STAFF_CANCELLED)]
    [InlineData(BookingCancelReason.SYSTEM_CLEANUP)]
    [InlineData(null)]
    public void Calculate_WhenCancellationIsNotTheCustomersFault_ProducesNoEvent(BookingCancelReason? reason)
    {
        var summary = Calculate(Cancelled(reason, paid: true, maxRefundPercent: 0m));

        Assert.Empty(summary.Events);
    }

    [Fact]
    public void Calculate_WhenBookingIsNotFinishedBeforeRequestedAt_ProducesNoEvent()
    {
        var summary = Calculate(
            Played(BookingStatus.COMPLETED, new DateOnly(2026, 10, 25)),                                // kết thúc sau requestedAt
            Played(BookingStatus.COMPLETED, new DateOnly(2026, 10, 20), new TimeOnly(10, 30)),          // 03:30Z: đang chơi lúc requestedAt 03:00Z
            Played(BookingStatus.IN_PROGRESS, new DateOnly(2026, 10, 1)),
            Played(BookingStatus.CONFIRMED, new DateOnly(2026, 10, 1)),
            Cancelled(BookingCancelReason.PAYMENT_EXPIRED, cancelledAt: RequestedAt),
            Cancelled(BookingCancelReason.CUSTOMER_CANCELLED, cancelledAt: RequestedAt.AddMinutes(1)),
            new CustomerHistoryEntry(Guid.NewGuid(), BookingStatus.COMPLETED, null, null, null, null, false, null));

        Assert.Equal(new CustomerHistorySummary(0, 0, 0, 0, 0, null, []), summary);
    }

    [Fact]
    public void Calculate_WhenCancelledAtIsLocalTime_EventIsTheSameInstantInUtc()
    {
        var cancelledAt = RequestedAt.AddHours(-5);

        var summary = Calculate(Cancelled(BookingCancelReason.PAYMENT_EXPIRED, cancelledAt: cancelledAt.ToLocalTime()));

        var item = Assert.Single(summary.Events);
        Assert.Equal(cancelledAt, item.OccurredAtUtc);
        Assert.Equal(DateTimeKind.Utc, item.OccurredAtUtc.Kind);
    }

    [Fact]
    public void Calculate_WhenPlayEndsAt2330VietnamOnNewYearsEve_EventIsAt1630Utc()
    {
        var summary = CustomerHistoryCalculator.Calculate(
            [PlayedBy(Guid.NewGuid(), BookingStatus.NO_SHOW, new DateOnly(2026, 12, 31), new TimeOnly(23, 30))],
            new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(new DateTime(2026, 12, 31, 16, 30, 0, DateTimeKind.Utc), Assert.Single(summary.Events).OccurredAtUtc);
    }

    [Fact]
    public void Calculate_WhenMoreThanTwentyEvents_KeepsTheTwentyNewestAndStillCountsEverything()
    {
        // 25 đơn hoàn tất xen kẽ không đến, mỗi đơn một ngày: 20 sự kiện mới nhất là ngày 6…25
        var entries = Enumerable.Range(1, 25)
            .Select(day => PlayedBy(Guid.NewGuid(), day % 5 == 0 ? BookingStatus.NO_SHOW : BookingStatus.COMPLETED,
                new DateOnly(2026, 9, day), new TimeOnly(20, 0)))
            .Reverse()
            .ToList();

        var summary = CustomerHistoryCalculator.Calculate(entries, RequestedAt);

        Assert.Equal((20, 5), (summary.CompletedCount, summary.NoShowCount));
        Assert.Equal(CustomerHistoryCalculator.MaxEvents, summary.Events.Count);
        Assert.Equal(
            Enumerable.Range(6, 20).Reverse().Select(day => DateTimeHelper.ToUtcFromVietnam(new DateOnly(2026, 9, day), new TimeOnly(20, 0))),
            summary.Events.Select(item => item.OccurredAtUtc));
        Assert.Equal(4, summary.Events.Count(item => item.Type == CustomerHistoryEventType.NO_SHOW)); // ngày 10, 15, 20, 25
    }

    [Fact]
    public void Calculate_WhenEventsShareAnInstant_OrdersByTypeNameThenBookingIdWhateverTheInputOrder()
    {
        var at = new DateTime(2026, 10, 5, 13, 0, 0, DateTimeKind.Utc); // 20:00 giờ VN: trùng giờ kết thúc chơi
        var idLow = Guid.Parse("00000000-0000-4000-8000-000000000001");
        var idHigh = Guid.Parse("ffffffff-0000-4000-8000-000000000001");
        var idMid = Guid.Parse("7fffffff-0000-4000-8000-000000000001");
        var entries = new List<CustomerHistoryEntry>
        {
            CancelledBy(idHigh, BookingCancelReason.PAYMENT_EXPIRED, at),
            PlayedBy(idHigh, BookingStatus.NO_SHOW, new DateOnly(2026, 10, 5), new TimeOnly(20, 0)),
            CancelledBy(idMid, BookingCancelReason.CUSTOMER_CANCELLED, at, paid: true, maxRefundPercent: 0m),
            PlayedBy(idLow, BookingStatus.COMPLETED, new DateOnly(2026, 10, 5), new TimeOnly(20, 0)),
            CancelledBy(idLow, BookingCancelReason.CUSTOMER_CANCELLED, at),
            PlayedBy(idMid, BookingStatus.COMPLETED, new DateOnly(2026, 10, 5), new TimeOnly(20, 0)),
            PlayedBy(idHigh, BookingStatus.COMPLETED, new DateOnly(2026, 10, 5), new TimeOnly(20, 0))
        };
        (CustomerHistoryEventType, Guid)[] expected =
        [
            (CustomerHistoryEventType.CANCELLED, idLow),
            (CustomerHistoryEventType.COMPLETED, idLow),
            (CustomerHistoryEventType.COMPLETED, idMid),
            (CustomerHistoryEventType.COMPLETED, idHigh),
            (CustomerHistoryEventType.LATE_CANCELLED, idMid),
            (CustomerHistoryEventType.NO_SHOW, idHigh),
            (CustomerHistoryEventType.PAYMENT_EXPIRED, idHigh)
        ];

        var rng = new Random(20261211);
        for (var round = 0; round < 20; round++)
        {
            var shuffled = entries.OrderBy(_ => rng.Next()).ToList();

            var summary = CustomerHistoryCalculator.Calculate(shuffled, RequestedAt);

            Assert.Equal(expected, summary.Events.Select(item => (item.Type, item.BookingId)));
        }
    }

    [Fact]
    public void Calculate_OnRandomHistories_EventsRespectCountersOrderAndWindow()
    {
        var rng = new Random(20261215);
        var reasons = new BookingCancelReason?[]
        {
            BookingCancelReason.PAYMENT_EXPIRED, BookingCancelReason.CUSTOMER_CANCELLED, BookingCancelReason.CUSTOMER_CANCELLED,
            BookingCancelReason.STAFF_CANCELLED, BookingCancelReason.SYSTEM_CLEANUP, BookingCancelReason.APPROVAL_EXPIRED, null
        };
        var statuses = new[]
        {
            BookingStatus.COMPLETED, BookingStatus.NO_SHOW, BookingStatus.CANCELLED, BookingStatus.CANCELLED_REFUNDED,
            BookingStatus.CANCELLED_PENDING_REFUND, BookingStatus.CONFIRMED, BookingStatus.IN_PROGRESS
        };

        for (var round = 0; round < 300; round++)
        {
            var entries = Enumerable.Range(0, rng.Next(0, 45)).Select(_ =>
            {
                var status = statuses[rng.Next(statuses.Length)];
                // Mốc rơi quanh requestedAt (cả trước lẫn sau) và hay trùng nhau để thử khóa phụ
                var date = DateOnly.FromDateTime(RequestedAt).AddDays(-rng.Next(-2, 30));
                var end = new TimeOnly(rng.Next(6, 24), rng.Next(2) * 30);
                var cancelledAt = RequestedAt.AddHours(-rng.Next(-24, 24 * 30));
                var refund = new decimal?[] { null, 0m, 50m, 99.99m, 100m }[rng.Next(5)];
                return new CustomerHistoryEntry(
                    Guid.NewGuid(), status, reasons[rng.Next(reasons.Length)],
                    rng.Next(10) == 0 ? null : cancelledAt, date, end, rng.Next(2) == 0, refund);
            }).ToList();

            var summary = CustomerHistoryCalculator.Calculate(entries, RequestedAt);
            var total = summary.CompletedCount + summary.NoShowCount + summary.CancelledCount + summary.LateCancelledCount + summary.PaymentExpiredCount;

            Assert.Equal(Math.Min(total, CustomerHistoryCalculator.MaxEvents), summary.Events.Count);
            Assert.All(summary.Events.GroupBy(item => item.Type), group => Assert.True(group.Count() <= CounterOf(summary, group.Key)));
            Assert.All(summary.Events, item => Assert.True(item.OccurredAtUtc < RequestedAt));
            for (var i = 1; i < summary.Events.Count; i++)
            {
                var (previous, current) = (summary.Events[i - 1], summary.Events[i]);
                Assert.True(previous.OccurredAtUtc >= current.OccurredAtUtc, $"vòng {round}: sự kiện {i} mới hơn sự kiện trước");
                if (previous.OccurredAtUtc == current.OccurredAtUtc)
                    Assert.True(
                        string.CompareOrdinal($"{previous.Type}|{previous.BookingId:D}", $"{current.Type}|{current.BookingId:D}") < 0,
                        $"vòng {round}: hai sự kiện cùng thời điểm sai khóa phụ");
            }

            // Ít hơn 20 thì đủ mọi sự kiện: số mỗi loại bằng đúng bộ đếm
            if (total <= CustomerHistoryCalculator.MaxEvents)
                Assert.All(Enum.GetValues<CustomerHistoryEventType>(),
                    type => Assert.Equal(CounterOf(summary, type), summary.Events.Count(item => item.Type == type)));
            Assert.Equal(summary, CustomerHistoryCalculator.Calculate(Enumerable.Reverse(entries), RequestedAt));
        }
    }
}
