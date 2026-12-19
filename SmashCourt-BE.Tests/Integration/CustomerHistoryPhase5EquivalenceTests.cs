using System.Globalization;
using System.Text.Json.Nodes;
using SmashCourt_BE.Services.Deposit;
using Microsoft.EntityFrameworkCore;
using SmashCourt_BE.Helpers;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;
using SmashCourt_BE.Repositories;

namespace SmashCourt_BE.Tests.Integration;

/// <summary>
/// Đối chiếu lịch sử khách do BE tính (repository + calculator) với truy vấn Phase 5
/// <c>export_smashcourt_bookings.sql</c> trên cùng dữ liệu: mỗi booking của khách là một "điểm kiểm" với
/// <c>created_at</c> riêng, nên mọi quy tắc thời gian (so nghiêm ngặt, đổi giờ VN sang UTC, ranh giới nửa đêm)
/// đều bị so với bản gốc; so cả số đếm lẫn 20 sự kiện có ngày gần nhất (thứ tự, khóa phụ khi trùng thời điểm). Chỉ chạy khi có thư mục TADSS-Runtime cạnh repo BE (máy dev); trên CI bỏ qua.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Catalog", "BE-UT-09")]
public sealed class CustomerHistoryPhase5EquivalenceTests(PostgreSqlIntegrationFixture fixture) : IntegrationTestBase(fixture)
{
    private const int BookingCount = 60;
    private static readonly DateOnly FirstPlayDate = new(2026, 1, 1);

    private sealed record Probe(Guid Id, DateTime CreatedAt);

    // Các lý do hủy không do khách; BE ghi SYSTEM cho cả hết hạn duyệt, TADSS từ chối và dọn đơn nên chỉ lý do hủy phân biệt được
    private static readonly (CancelSourceEnum Source, BookingCancelReason Reason)[] NotCustomerCancellations =
    [
        (CancelSourceEnum.STAFF, BookingCancelReason.STAFF_CANCELLED),
        (CancelSourceEnum.SYSTEM, BookingCancelReason.APPROVAL_EXPIRED),
        (CancelSourceEnum.SYSTEM, BookingCancelReason.POLICY_REJECTED),
        (CancelSourceEnum.SYSTEM, BookingCancelReason.SYSTEM_CLEANUP),
        (CancelSourceEnum.STAFF, BookingCancelReason.APPROVAL_REJECTED)
    ];

    [Fact]
    public async Task Calculate_WhenComparedWithPhase5ExportSql_GivesSameCountsAtEveryBooking()
    {
        var sqlPath = Phase5ExportSql.FindPath();
        if (sqlPath == null)
            return; // Không có TADSS-Runtime cạnh repo BE (CI)

        var customer = await Seeder.SeedCustomerAsync();
        var probes = await SeedMixedHistoryAsync(customer, new Random(20261020));
        probes.AddRange(await SeedSameInstantHistoryAsync(customer));

        var expectedRows = await Phase5ExportSql.RunAsync(DbContext, sqlPath, probes.Select(p => p.Id).ToHashSet());
        var historyColumns = new[] { "history_completed", "history_no_show", "history_cancelled", "history_late_cancelled", "history_payment_expired" };
        var expected = expectedRows.ToDictionary(row => row.Key, row => historyColumns.Select(c => (int)(long)row.Value[c]!).ToArray());

        var expectedEvents = expectedRows.ToDictionary(row => row.Key, row => ReadEvents((string)row.Value["history_events"]!));

        var repository = new CustomerHistoryRepository(DbContext);
        var mismatches = new List<string>();
        var eventMismatches = new List<string>();
        var totals = new int[5];
        var probesAtTheCap = 0;
        var probesWithTies = 0;
        foreach (var probe in probes)
        {
            var entries = await repository.GetEntriesAsync(customer.Id, probe.Id);
            var actual = CustomerHistoryCalculator.Calculate(entries, probe.CreatedAt);
            var actualCounts = new[]
            {
                actual.CompletedCount, actual.NoShowCount, actual.CancelledCount, actual.LateCancelledCount, actual.PaymentExpiredCount
            };
            for (var i = 0; i < totals.Length; i++)
                totals[i] += actualCounts[i];

            var expectedCounts = expected[probe.Id];
            if (!expectedCounts.SequenceEqual(actualCounts))
                mismatches.Add($"{probe.CreatedAt:O}: SQL=[{string.Join(",", expectedCounts)}] BE=[{string.Join(",", actualCounts)}]");

            var actualEvents = actual.Events.Select(e => (e.Type.ToString(), e.OccurredAtUtc)).ToList();
            if (!expectedEvents[probe.Id].SequenceEqual(actualEvents))
                eventMismatches.Add($"{probe.CreatedAt:O}: SQL=[{Describe(expectedEvents[probe.Id])}] BE=[{Describe(actualEvents)}]");
            if (actual.Events.Count == CustomerHistoryCalculator.MaxEvents && actualCounts.Sum() > CustomerHistoryCalculator.MaxEvents)
                probesAtTheCap++;
            if (actual.Events.Zip(actual.Events.Skip(1)).Any(pair => pair.First.OccurredAtUtc == pair.Second.OccurredAtUtc))
                probesWithTies++;
        }

        Assert.True(mismatches.Count == 0,
            $"{mismatches.Count}/{probes.Count} điểm kiểm lệch (completed, no_show, cancelled, late, payment_expired):\n{string.Join("\n", mismatches.Take(10))}");
        // Dữ liệu phải đủ đa dạng để phép so sánh có ý nghĩa: mọi ô đều có giá trị khác 0 ở ít nhất một điểm kiểm
        Assert.All(totals, total => Assert.True(total > 0, $"Một ô chưa được phủ: [{string.Join(",", totals)}]"));

        // Sự kiện có ngày: bản export chọn đúng 20 sự kiện như BE, cùng thứ tự kể cả khi trùng thời điểm
        Assert.True(eventMismatches.Count == 0,
            $"{eventMismatches.Count}/{probes.Count} điểm kiểm lệch sự kiện:\n{string.Join("\n", eventMismatches.Take(5))}");
        Assert.True(probesAtTheCap > 0, "Chưa có điểm kiểm nào nhiều hơn 20 sự kiện");
        Assert.True(probesWithTies > 0, "Chưa có điểm kiểm nào có hai sự kiện cùng thời điểm");
    }

    // Sau toàn bộ lịch sử ngẫu nhiên: năm đơn kết thúc đúng cùng một thời điểm (giờ kết thúc chơi = lúc hủy), để so khóa phụ
    // (tên loại rồi id đơn) giữa BE và bản export ở đầu danh sách 20 sự kiện; cùng thời điểm đó thêm bốn đơn hủy không do khách mà
    // BE ghi cancel_source SYSTEM hoặc STAFF: cả hai phía đều không được tính (phân loại theo lý do hủy, không theo nguồn hủy)
    private async Task<List<Probe>> SeedSameInstantHistoryAsync(User customer)
    {
        var seed = await Seeder.SeedBranchWithCourtAsync();
        var playDate = FirstPlayDate.AddDays(BookingCount + 5);
        var playEnd = new TimeOnly(20, 0);
        var instant = DateTimeHelper.ToUtcFromVietnam(playDate, playEnd);
        var createdAt = instant.AddDays(-10);
        var probes = new List<Probe>();

        async Task<Booking> AddAsync(BookingStatus status, BookingCancelReason? reason, CancelSourceEnum? source)
        {
            var booking = TestDataSeeder.NewBooking(seed.Branch.Id, customer.Id, status, createdAt);
            booking.CancelReason = reason;
            booking.CancelSource = source;
            if (reason != null)
                booking.CancelledAt = instant;
            DbContext.Bookings.Add(booking);
            DbContext.BookingCourts.Add(TestDataSeeder.NewBookingCourt(
                booking.Id, seed.Court.Id, playDate, playEnd.AddMinutes(-60), playEnd, isActive: false));
            await DbContext.SaveChangesAsync();
            probes.Add(new Probe(booking.Id, createdAt));
            return booking;
        }

        await AddAsync(BookingStatus.COMPLETED, null, null);
        await AddAsync(BookingStatus.COMPLETED, null, null);
        await AddAsync(BookingStatus.NO_SHOW, null, null);
        await AddAsync(BookingStatus.CANCELLED, BookingCancelReason.PAYMENT_EXPIRED, CancelSourceEnum.SYSTEM);
        var late = await AddAsync(BookingStatus.CANCELLED_REFUNDED, BookingCancelReason.CUSTOMER_CANCELLED, CancelSourceEnum.CUSTOMER);
        await Seeder.SeedPaymentAsync(late, PaymentTxStatus.REFUNDED, 50m);
        await AddAsync(BookingStatus.CANCELLED, BookingCancelReason.APPROVAL_EXPIRED, CancelSourceEnum.SYSTEM);
        await AddAsync(BookingStatus.CANCELLED, BookingCancelReason.POLICY_REJECTED, CancelSourceEnum.SYSTEM);
        await AddAsync(BookingStatus.CANCELLED, BookingCancelReason.SYSTEM_CLEANUP, CancelSourceEnum.SYSTEM);
        await AddAsync(BookingStatus.CANCELLED, BookingCancelReason.APPROVAL_REJECTED, CancelSourceEnum.STAFF);

        // Đơn đang xét tạo sau thời điểm đó: thấy cả năm sự kiện trùng thời điểm ở đầu danh sách
        var probe = TestDataSeeder.NewBooking(seed.Branch.Id, customer.Id, BookingStatus.PENDING, instant.AddHours(1));
        DbContext.Bookings.Add(probe);
        await DbContext.SaveChangesAsync();
        probes.Add(new Probe(probe.Id, probe.CreatedAt));
        return probes;
    }

    // Cột history_events: [{"type": "...", "occurredAt": "...Z"}], mốc UTC tới micro giây
    private static List<(string Type, DateTime OccurredAtUtc)> ReadEvents(string json) =>
        JsonNode.Parse(json)!.AsArray()
            .Select(item => (
                item!["type"]!.GetValue<string>(),
                DateTime.ParseExact(item["occurredAt"]!.GetValue<string>(), "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'",
                    CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal)))
            .ToList();

    private static string Describe(IEnumerable<(string Type, DateTime OccurredAtUtc)> events) =>
        string.Join(", ", events.Select(e => $"{e.Type}@{e.OccurredAtUtc:O}"));

    // Dựng lịch sử hỗn hợp; mốc created_at/cancelled_at của booking sau được đặt sát (trùng, ±1 µs, ±1 phút, ±1 giờ) mốc kết thúc của booking trước
    private async Task<List<Probe>> SeedMixedHistoryAsync(User customer, Random rng)
    {
        var seed = await Seeder.SeedBranchWithCourtAsync();
        var anchors = new List<DateTime>(); // mốc kết thúc chơi và mốc hủy của các booking đã dựng
        TimeSpan[] deltas =
        [
            TimeSpan.Zero, TimeSpan.FromTicks(-10), TimeSpan.FromTicks(10), TimeSpan.FromMinutes(-1),
            TimeSpan.FromMinutes(1), TimeSpan.FromHours(-1), TimeSpan.FromHours(1), TimeSpan.FromHours(10)
        ];
        var probes = new List<Probe>();

        for (var i = 0; i < BookingCount; i++)
        {
            var playDate = FirstPlayDate.AddDays(i);
            var playEnd = new TimeOnly(rng.Next(8, 23), rng.Next(2) * 30);
            var playEndUtc = DateTimeHelper.ToUtcFromVietnam(playDate, playEnd);
            var createdAt = anchors.Count == 0 || rng.Next(5) == 0
                ? playEndUtc.AddMinutes(rng.Next(-3000, 3000))
                : anchors[rng.Next(anchors.Count)] + deltas[rng.Next(deltas.Length)];

            var kind = rng.Next(9);
            var status = kind switch
            {
                0 or 7 => BookingStatus.COMPLETED,
                1 => BookingStatus.NO_SHOW,
                2 or 3 or 4 or 5 => new[] { BookingStatus.CANCELLED, BookingStatus.CANCELLED_PENDING_REFUND, BookingStatus.CANCELLED_REFUNDED }[rng.Next(3)],
                _ => BookingStatus.PENDING
            };

            var booking = TestDataSeeder.NewBooking(seed.Branch.Id, customer.Id, status, createdAt);
            var cancelledAt = createdAt + new[] { TimeSpan.Zero, TimeSpan.FromTicks(10), TimeSpan.FromMinutes(5), TimeSpan.FromHours(3), TimeSpan.FromDays(2) }[rng.Next(5)];
            switch (kind)
            {
                case 2: // hết hạn thanh toán (Phase 5: cancel_source SYSTEM)
                    booking.CancelSource = CancelSourceEnum.SYSTEM;
                    booking.CancelReason = BookingCancelReason.PAYMENT_EXPIRED;
                    break;
                case 3 or 4: // khách tự hủy: chưa trả (kind 3) hoặc đã trả với tỷ lệ hoàn khác nhau (kind 4)
                    booking.CancelSource = rng.Next(2) == 0 ? CancelSourceEnum.CUSTOMER : CancelSourceEnum.LINK;
                    booking.CancelReason = BookingCancelReason.CUSTOMER_CANCELLED;
                    break;
                case 5: // hủy không do khách, nguồn hủy như BE ghi: không tính (chọn theo vị trí, không rút thêm số ngẫu nhiên)
                    (booking.CancelSource, booking.CancelReason) = NotCustomerCancellations[i % NotCustomerCancellations.Length];
                    break;
            }

            if (kind is >= 2 and <= 5)
                booking.CancelledAt = cancelledAt;
            DbContext.Bookings.Add(booking);
            if (kind != 7 && kind != 8) // kind 7: hoàn tất nhưng không có dòng sân; kind 8: đơn đang mở
                DbContext.BookingCourts.Add(TestDataSeeder.NewBookingCourt(
                    booking.Id, seed.Court.Id, playDate, playEnd.AddMinutes(-60), playEnd));
            await DbContext.SaveChangesAsync();

            if (kind == 3 && rng.Next(2) == 0)
                await Seeder.SeedPaymentAsync(booking, PaymentTxStatus.PENDING);
            if (kind == 4)
            {
                var refunds = new[] { Array.Empty<decimal>(), [0m], [50m], [99.99m], [100m], [30m, 100m] }[rng.Next(6)];
                await Seeder.SeedPaymentAsync(booking, rng.Next(2) == 0 ? PaymentTxStatus.SUCCESS : PaymentTxStatus.REFUNDED, refunds);
            }

            if (kind is 0 or 1)
                anchors.Add(playEndUtc);
            if (kind is >= 2 and <= 5)
                anchors.Add(cancelledAt);
            probes.Add(new Probe(booking.Id, createdAt));
        }

        return probes;
    }
}
