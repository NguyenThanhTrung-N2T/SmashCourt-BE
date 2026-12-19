using System.Text.Json;
using SmashCourt_BE.Configurations;
using SmashCourt_BE.Helpers;
using SmashCourt_BE.Integrations.Tadss;
using SmashCourt_BE.Integrations.Tadss.DTOs;
using SmashCourt_BE.Models.Deposit;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;
using SmashCourt_BE.Models.ViewModels;
using SmashCourt_BE.Repositories;
using SmashCourt_BE.Services.Deposit;
using SmashCourt_BE.Tests.TestData;

namespace SmashCourt_BE.Tests.Integration;

/// <summary>
/// BE-UT-09 (phần sự kiện có ngày) trên PostgreSQL thật: repository + calculator dựng <c>customer.history.events</c> của contract v3 từ lịch sử
/// giống thật (nhiều chi nhánh, đơn đã trả tiền và được hoàn, đơn đang chơi, đơn tương lai), rồi mapper ra JSON hợp lệ schema v3.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Catalog", "BE-UT-09")]
public sealed class CustomerHistoryEventTests(PostgreSqlIntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    // Thời điểm tạo đơn đang xét: 10:00 giờ VN ngày 15/12/2026
    private static readonly DateTime RequestedAt = new(2026, 12, 15, 3, 0, 0, DateTimeKind.Utc);
    private static readonly TadssSettings Settings = new() { BranchTimeZone = "Asia/Ho_Chi_Minh" };

    private CustomerHistoryRepository Repository => new(DbContext);

    /// <summary>
    /// Thêm một đơn của khách. Đơn đã kết thúc hoặc đã hủy có sân <c>is_active = false</c> như BE thật, nên nhiều đơn được chung một sân, một giờ;
    /// <paramref name="refunds"/> khác null thì có một Payment đã thu (SUCCESS, hoặc REFUNDED khi có khoản hoàn).
    /// </summary>
    private async Task<Booking> AddAsync(
        BranchSeedData branch,
        User customer,
        BookingStatus status,
        DateOnly playDate,
        TimeOnly playEnd,
        BookingCancelReason? reason = null,
        CancelSourceEnum? source = null,
        DateTime? cancelledAt = null,
        decimal[]? refunds = null)
    {
        var booking = TestDataSeeder.NewBooking(branch.Branch.Id, customer.Id, status, RequestedAt.AddDays(-60));
        booking.CancelReason = reason;
        booking.CancelSource = source;
        if (cancelledAt != null)
            booking.CancelledAt = cancelledAt;
        DbContext.Bookings.Add(booking);
        var finished = !BookingStatusTransition.GetActiveStatuses().Contains(status);
        DbContext.BookingCourts.Add(TestDataSeeder.NewBookingCourt(
            booking.Id, branch.Court.Id, playDate, playEnd.AddHours(-1), playEnd, isActive: !finished));
        await DbContext.SaveChangesAsync();
        if (refunds != null)
            await Seeder.SeedPaymentAsync(booking, refunds.Length == 0 ? PaymentTxStatus.SUCCESS : PaymentTxStatus.REFUNDED, refunds);
        return booking;
    }

    private async Task<CustomerHistorySummary> CalculateAsync(User customer, DateTime? requestedAt = null) =>
        CustomerHistoryCalculator.Calculate(await Repository.GetEntriesAsync(customer.Id, Guid.NewGuid()), requestedAt ?? RequestedAt);

    private static int Total(CustomerHistorySummary summary) =>
        summary.CompletedCount + summary.NoShowCount + summary.CancelledCount + summary.LateCancelledCount + summary.PaymentExpiredCount;

    private static BookingDecisionSnapshot Snapshot(User customer, BranchSeedData branch) => new(
        Guid.NewGuid(), branch.Branch.Id, customer.Id, RequestedAt, 200_000m, null, customer.CreatedAt, 2,
        [new BookingDecisionCourt(branch.Court.Id, Guid.NewGuid(), new DateOnly(2026, 12, 20), new TimeOnly(18, 0), new TimeOnly(19, 0), 200_000m)]);

    [Fact]
    public async Task TwentyFiveFinishedBookingsAcrossTwoBranches_SendTheTwentyNewestEvents_WhileCountsStayTwentyFive()
    {
        var hanoi = await Seeder.SeedBranchWithCourtAsync();
        var saigon = await Seeder.SeedBranchWithCourtAsync();
        var customer = await Seeder.SeedCustomerAsync(new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var expected = new List<(CustomerHistoryEventType Type, DateTime At)>();

        // 25 đơn, mỗi ngày một đơn từ 01/11, xen kẽ hai chi nhánh và năm loại kết cục
        for (var i = 0; i < 25; i++)
        {
            var branch = i % 2 == 0 ? hanoi : saigon;
            var day = new DateOnly(2026, 11, 1).AddDays(i);
            var playEnd = new TimeOnly(19 + i % 3, 30);
            var cancelledAt = DateTimeHelper.ToUtcFromVietnam(day, new TimeOnly(8, 0)).AddTicks(10 * i);
            switch (i % 5)
            {
                case 0:
                    await AddAsync(branch, customer, BookingStatus.COMPLETED, day, playEnd);
                    expected.Add((CustomerHistoryEventType.COMPLETED, DateTimeHelper.ToUtcFromVietnam(day, playEnd)));
                    break;
                case 1:
                    await AddAsync(branch, customer, BookingStatus.NO_SHOW, day, playEnd);
                    expected.Add((CustomerHistoryEventType.NO_SHOW, DateTimeHelper.ToUtcFromVietnam(day, playEnd)));
                    break;
                case 2: // khách hủy sát giờ, được hoàn 50 %
                    await AddAsync(branch, customer, BookingStatus.CANCELLED_REFUNDED, day, playEnd, BookingCancelReason.CUSTOMER_CANCELLED,
                        CancelSourceEnum.CUSTOMER, cancelledAt, [50m]);
                    expected.Add((CustomerHistoryEventType.LATE_CANCELLED, cancelledAt));
                    break;
                case 3: // khách hủy sớm, được hoàn đủ
                    await AddAsync(branch, customer, BookingStatus.CANCELLED_REFUNDED, day, playEnd, BookingCancelReason.CUSTOMER_CANCELLED,
                        CancelSourceEnum.CUSTOMER, cancelledAt, [100m]);
                    expected.Add((CustomerHistoryEventType.CANCELLED, cancelledAt));
                    break;
                default:
                    await AddAsync(branch, customer, BookingStatus.CANCELLED, day, playEnd, BookingCancelReason.PAYMENT_EXPIRED,
                        CancelSourceEnum.SYSTEM, cancelledAt);
                    expected.Add((CustomerHistoryEventType.PAYMENT_EXPIRED, cancelledAt));
                    break;
            }
        }

        var summary = await CalculateAsync(customer);

        Assert.Equal((5, 5, 5, 5, 5), (summary.CompletedCount, summary.NoShowCount, summary.CancelledCount, summary.LateCancelledCount, summary.PaymentExpiredCount));
        Assert.Equal(25, Total(summary));
        Assert.Equal(expected.OrderByDescending(e => e.At).Take(20), summary.Events.Select(e => (e.Type, e.OccurredAtUtc)));
        Assert.DoesNotContain(summary.Events, e => e.OccurredAtUtc < DateTimeHelper.ToUtcFromVietnam(new DateOnly(2026, 11, 6), new TimeOnly(0, 0)));

        var json = JsonSerializer.Serialize(TadssDecisionRequestMapper.Map(Snapshot(customer, hanoi), summary, Settings), TadssJson.Options);
        var schema = TadssContractFiles.Evaluate(TadssContractFiles.DecisionRequest, json);
        Assert.True(schema.IsValid, TadssContractFiles.Describe(schema));
    }

    [Fact]
    public async Task FutureAndInProgressBookings_AreNeitherCountedNorSentAsEvents()
    {
        var branch = await Seeder.SeedBranchWithCourtAsync();
        var customer = await Seeder.SeedCustomerAsync();
        var finished = await AddAsync(branch, customer, BookingStatus.COMPLETED, new DateOnly(2026, 12, 14), new TimeOnly(21, 0));
        // Đơn đang chơi lúc tạo đơn mới (09:00–10:30 VN, tạo lúc 10:00 VN) dù trạng thái đã là COMPLETED khi đọc
        await AddAsync(branch, customer, BookingStatus.COMPLETED, new DateOnly(2026, 12, 15), new TimeOnly(10, 30));
        await AddAsync(branch, customer, BookingStatus.IN_PROGRESS, new DateOnly(2026, 12, 15), new TimeOnly(11, 0));
        await AddAsync(branch, customer, BookingStatus.CONFIRMED, new DateOnly(2026, 12, 20), new TimeOnly(19, 0));
        await AddAsync(branch, customer, BookingStatus.NO_SHOW, new DateOnly(2026, 12, 18), new TimeOnly(19, 0));
        await AddAsync(branch, customer, BookingStatus.CANCELLED, new DateOnly(2026, 12, 21), new TimeOnly(19, 0),
            BookingCancelReason.PAYMENT_EXPIRED, CancelSourceEnum.SYSTEM, RequestedAt.AddMinutes(5));

        var summary = await CalculateAsync(customer);

        Assert.Equal(1, Total(summary));
        var item = Assert.Single(summary.Events);
        Assert.Equal((CustomerHistoryEventType.COMPLETED, finished.Id), (item.Type, item.BookingId));
        Assert.Equal(DateTimeHelper.ToUtcFromVietnam(new DateOnly(2026, 12, 14), new TimeOnly(21, 0)), item.OccurredAtUtc);
    }

    [Fact]
    public async Task CustomerCancellations_FullRefundIsCancelled_PartialOrNoRefundIsLate_UnpaidIsCancelled()
    {
        var branch = await Seeder.SeedBranchWithCourtAsync();
        var customer = await Seeder.SeedCustomerAsync();
        var day = new DateOnly(2026, 12, 1);
        var at = new DateTime(2026, 11, 28, 2, 0, 0, DateTimeKind.Utc);
        var full = await AddAsync(branch, customer, BookingStatus.CANCELLED_REFUNDED, day, new TimeOnly(19, 0),
            BookingCancelReason.CUSTOMER_CANCELLED, CancelSourceEnum.CUSTOMER, at, [100m]);
        var half = await AddAsync(branch, customer, BookingStatus.CANCELLED_REFUNDED, day, new TimeOnly(19, 0),
            BookingCancelReason.CUSTOMER_CANCELLED, CancelSourceEnum.CUSTOMER, at.AddHours(1), [50m]);
        var noRefund = await AddAsync(branch, customer, BookingStatus.CANCELLED, day, new TimeOnly(19, 0),
            BookingCancelReason.CUSTOMER_CANCELLED, CancelSourceEnum.CUSTOMER, at.AddHours(2), []);
        var viaLink = await AddAsync(branch, customer, BookingStatus.CANCELLED, day, new TimeOnly(19, 0),
            BookingCancelReason.CUSTOMER_CANCELLED, CancelSourceEnum.LINK, at.AddHours(3));

        var summary = await CalculateAsync(customer);

        Assert.Equal((2, 2), (summary.CancelledCount, summary.LateCancelledCount));
        Assert.Equal(
            [
                (CustomerHistoryEventType.CANCELLED, viaLink.Id, at.AddHours(3)),
                (CustomerHistoryEventType.LATE_CANCELLED, noRefund.Id, at.AddHours(2)),
                (CustomerHistoryEventType.LATE_CANCELLED, half.Id, at.AddHours(1)),
                (CustomerHistoryEventType.CANCELLED, full.Id, at)
            ],
            summary.Events.Select(e => (e.Type, e.BookingId, e.OccurredAtUtc)));
    }

    [Fact]
    public async Task CancellationsByStaffSystemOrApprovalFlow_AreNotEvents_OnlyTheCustomersOwnAre()
    {
        var branch = await Seeder.SeedBranchWithCourtAsync();
        var customer = await Seeder.SeedCustomerAsync();
        var day = new DateOnly(2026, 12, 2);
        var at = new DateTime(2026, 11, 29, 2, 0, 0, DateTimeKind.Utc);
        (BookingCancelReason Reason, CancelSourceEnum Source)[] notCustomers =
        [
            (BookingCancelReason.STAFF_CANCELLED, CancelSourceEnum.STAFF),
            (BookingCancelReason.SYSTEM_CLEANUP, CancelSourceEnum.SYSTEM),
            (BookingCancelReason.APPROVAL_EXPIRED, CancelSourceEnum.SYSTEM),
            (BookingCancelReason.APPROVAL_REJECTED, CancelSourceEnum.STAFF),
            (BookingCancelReason.POLICY_REJECTED, CancelSourceEnum.SYSTEM)
        ];
        foreach (var (reason, source) in notCustomers)
            await AddAsync(branch, customer, BookingStatus.CANCELLED_REFUNDED, day, new TimeOnly(19, 0), reason, source, at, [100m]);
        var own = await AddAsync(branch, customer, BookingStatus.CANCELLED, day, new TimeOnly(19, 0),
            BookingCancelReason.CUSTOMER_CANCELLED, CancelSourceEnum.CUSTOMER, at);

        var summary = await CalculateAsync(customer);

        Assert.Equal(1, Total(summary));
        var item = Assert.Single(summary.Events);
        Assert.Equal((CustomerHistoryEventType.CANCELLED, own.Id), (item.Type, item.BookingId));
    }

    [Fact]
    public async Task PaymentExpiry_IsAnEventAtCancelledAtToTheMicrosecond_NotAtPlayTime()
    {
        var branch = await Seeder.SeedBranchWithCourtAsync();
        var customer = await Seeder.SeedCustomerAsync();
        var cancelledAt = new DateTime(2026, 12, 10, 4, 15, 30, DateTimeKind.Utc).AddTicks(1234560); // .123456
        await AddAsync(branch, customer, BookingStatus.CANCELLED, new DateOnly(2026, 12, 12), new TimeOnly(20, 0),
            BookingCancelReason.PAYMENT_EXPIRED, CancelSourceEnum.SYSTEM, cancelledAt);

        var summary = await CalculateAsync(customer);

        var item = Assert.Single(summary.Events);
        Assert.Equal(CustomerHistoryEventType.PAYMENT_EXPIRED, item.Type);
        Assert.Equal(cancelledAt, item.OccurredAtUtc);
        Assert.Equal(DateTimeKind.Utc, item.OccurredAtUtc.Kind);
        var request = TadssDecisionRequestMapper.Map(Snapshot(customer, branch), summary, Settings);
        Assert.Equal("2026-12-10T11:15:30.123456+07:00",
            JsonDocument.Parse(JsonSerializer.Serialize(request, TadssJson.Options)).RootElement
                .GetProperty("customer").GetProperty("history").GetProperty("events")[0].GetProperty("occurredAt").GetString());
    }

    [Fact]
    public async Task BookingEndingAt2330VietnamOnNewYearsEve_IsSentAsThatInstant()
    {
        var branch = await Seeder.SeedBranchWithCourtAsync();
        var customer = await Seeder.SeedCustomerAsync();
        await AddAsync(branch, customer, BookingStatus.COMPLETED, new DateOnly(2026, 12, 31), new TimeOnly(23, 30));
        var requestedAt = DateTimeHelper.ToUtcFromVietnam(new DateOnly(2027, 1, 1), new TimeOnly(0, 10));

        var summary = await CalculateAsync(customer, requestedAt);

        Assert.Equal(new DateTime(2026, 12, 31, 16, 30, 0, DateTimeKind.Utc), Assert.Single(summary.Events).OccurredAtUtc);
        Assert.Equal(new DateTime(2026, 12, 31, 16, 30, 0, DateTimeKind.Utc), summary.LastCompletedAtUtc);
        // Tạo đơn lúc 23:20 VN thì đơn đó chưa kết thúc
        Assert.Empty((await CalculateAsync(customer, requestedAt.AddMinutes(-50))).Events);
    }

    [Fact]
    public async Task RealisticRandomHistory_EventsNeverExceedCounters_AreNewestFirst_AndTheRequestIsByteIdenticalOnEveryRead()
    {
        var branches = new[] { await Seeder.SeedBranchWithCourtAsync(), await Seeder.SeedBranchWithCourtAsync() };
        var customer = await Seeder.SeedCustomerAsync();
        var rng = new Random(20261215);
        var tiedCancel = new DateTime(2026, 12, 5, 13, 0, 0, DateTimeKind.Utc); // = 20:00 giờ VN, trùng giờ kết thúc của nhiều đơn
        for (var i = 0; i < 40; i++)
        {
            var branch = branches[rng.Next(branches.Length)];
            var day = new DateOnly(2026, 12, rng.Next(1, 20));
            var end = rng.Next(3) == 0 ? new TimeOnly(20, 0) : new TimeOnly(rng.Next(7, 23), 30 * rng.Next(2));
            var cancelledAt = rng.Next(3) == 0 ? tiedCancel : RequestedAt.AddHours(-rng.Next(-48, 24 * 14));
            switch (rng.Next(6))
            {
                case 0: await AddAsync(branch, customer, BookingStatus.COMPLETED, day, end); break;
                case 1: await AddAsync(branch, customer, BookingStatus.NO_SHOW, day, end); break;
                case 2:
                    await AddAsync(branch, customer, BookingStatus.CANCELLED_REFUNDED, day, end, BookingCancelReason.CUSTOMER_CANCELLED,
                        CancelSourceEnum.CUSTOMER, cancelledAt, [new[] { 0m, 50m, 100m }[rng.Next(3)]]);
                    break;
                case 3:
                    await AddAsync(branch, customer, BookingStatus.CANCELLED, day, end, BookingCancelReason.PAYMENT_EXPIRED,
                        CancelSourceEnum.SYSTEM, cancelledAt);
                    break;
                case 4:
                    await AddAsync(branch, customer, BookingStatus.CANCELLED, day, end, BookingCancelReason.STAFF_CANCELLED,
                        CancelSourceEnum.STAFF, cancelledAt);
                    break;
                default:
                    await AddAsync(branch, customer, BookingStatus.CONFIRMED, new DateOnly(2027, 1, 1).AddDays(i), end); // đơn tương lai, sân còn giữ nên mỗi đơn một ngày
                    break;
            }
        }

        var first = await CalculateAsync(customer);
        var second = await CalculateAsync(customer);

        Assert.Equal(first, second);
        Assert.Equal(Math.Min(Total(first), CustomerHistoryCalculator.MaxEvents), first.Events.Count);
        Assert.True(first.Events.Count(e => e.Type == CustomerHistoryEventType.COMPLETED) <= first.CompletedCount);
        Assert.True(first.Events.Count(e => e.Type == CustomerHistoryEventType.NO_SHOW) <= first.NoShowCount);
        Assert.True(first.Events.Count(e => e.Type == CustomerHistoryEventType.CANCELLED) <= first.CancelledCount);
        Assert.True(first.Events.Count(e => e.Type == CustomerHistoryEventType.LATE_CANCELLED) <= first.LateCancelledCount);
        Assert.True(first.Events.Count(e => e.Type == CustomerHistoryEventType.PAYMENT_EXPIRED) <= first.PaymentExpiredCount);
        Assert.All(first.Events.Zip(first.Events.Skip(1)), pair => Assert.True(pair.First.OccurredAtUtc >= pair.Second.OccurredAtUtc));
        Assert.All(first.Events, e => Assert.True(e.OccurredAtUtc < RequestedAt));

        var snapshot = Snapshot(customer, branches[0]);
        var json = JsonSerializer.Serialize(TadssDecisionRequestMapper.Map(snapshot, first, Settings), TadssJson.Options);
        var reversed = CustomerHistoryCalculator.Calculate((await Repository.GetEntriesAsync(customer.Id, Guid.NewGuid())).Reverse(), RequestedAt);
        Assert.Equal(json, JsonSerializer.Serialize(TadssDecisionRequestMapper.Map(snapshot, reversed, Settings), TadssJson.Options));
        var schema = TadssContractFiles.Evaluate(TadssContractFiles.DecisionRequest, json);
        Assert.True(schema.IsValid, TadssContractFiles.Describe(schema));
    }
}
