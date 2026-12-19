using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SmashCourt_BE.Jobs.Interfaces;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;

namespace SmashCourt_BE.Tests.Integration.Http;

/// <summary>
/// BE-IT-32 (D7, P6-68): lệnh hủy ghi <c>bookings.cancel_refund_percent</c> = đúng % đã dùng để tạo khoản hoàn, trong cùng câu cập nhật hủy.
/// Chính sách hủy không lưu lịch sử và xóa được, nên cột này là bằng chứng duy nhất cho một đơn hủy hoàn 0 % (SC6-8, SC6-15). Hủy do hệ
/// thống / Manager / TADSS không tính hoàn theo chính sách nên để NULL.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Category", "Http")]
[Trait("Category", "Booking")]
[Trait("Catalog", "BE-IT-32")]
public sealed class CancelRefundPercentTests(PostgreSqlIntegrationFixture database, HttpTestHostFixture host)
    : PaymentCancellationTestBase(database, host)
{
    private async Task AssertPercentAsync(Guid bookingId, decimal? expected)
    {
        var booking = await RequireBookingAsync(bookingId);
        Assert.Equal(expected, booking.CancelRefundPercent);
    }

    // ───────────────────────── Hủy theo chính sách: ghi đúng % ─────────────────────────

    [Fact]
    public async Task CustomerCancelsAPaidOrderWithFullRefund_RecordsOneHundred()
    {
        await EnsureCancelPoliciesAsync();
        var order = await BookPaidAsync();

        await AssertApiStatusAsync(HttpStatusCode.OK, await CustomerCancelAsync(order.Customer, order.BookingId));

        await AssertPercentAsync(order.BookingId, 100m);
        Assert.All(await ReadRefundsAsync(order.BookingId), r => Assert.Equal(100m, r.RefundPercent));
    }

    [Fact]
    public async Task CustomerCancelsInTheHalfRefundWindow_RecordsFiftyAndTheRefundsCarryTheSamePercent()
    {
        await EnsureCancelPoliciesAsync();
        var order = await BookPaidAsync();
        await MovePlayToHoursAheadAsync(order.BookingId, 13);

        await AssertApiStatusAsync(HttpStatusCode.OK, await CustomerCancelAsync(order.Customer, order.BookingId));

        await AssertPercentAsync(order.BookingId, 50m);
        var refund = Assert.Single(await ReadRefundsAsync(order.BookingId));
        Assert.Equal((50m, 100_000m), (refund.RefundPercent, refund.Amount));
    }

    [Fact]
    public async Task StaffCancelsAfterThePlayStarted_RecordsZeroNotNull_AndCreatesNoRefund()
    {
        // 0 % là một quyết định đã ghi (không phải "chưa biết"): đây là điều SC6-8 cần để chấp nhận đơn hủy có thu mà không có khoản hoàn
        await EnsureCancelPoliciesAsync();
        var order = await BookPaidAsync();
        await MovePlayToJustStartedAsync(order.BookingId);

        await AssertApiStatusAsync(HttpStatusCode.OK,
            await StaffCancelAsync(await SeedStaffAsync(order.Court.BranchId), order.BookingId));

        var booking = await RequireBookingAsync(order.BookingId);
        Assert.Equal(BookingStatus.CANCELLED, booking.Status);
        Assert.Equal(0m, booking.CancelRefundPercent);
        Assert.Empty(await ReadRefundsAsync(order.BookingId));
    }

    [Fact]
    public async Task CancelOfAnUnpaidOrder_StillRecordsThePolicyPercent()
    {
        // Chưa trả đồng nào ⇒ không có khoản hoàn, nhưng % theo chính sách vẫn là 100 (hoàn 0 đ vì chưa thu, không phải vì chính sách)
        await EnsureCancelPoliciesAsync();
        var order = await BookPendingAsync();

        await AssertApiStatusAsync(HttpStatusCode.OK, await CustomerCancelAsync(order.Customer, order.BookingId));

        await AssertPercentAsync(order.BookingId, 100m);
        Assert.Empty(await ReadRefundsAsync(order.BookingId));
    }

    [Fact]
    public async Task StaffCancel_RecordsThePercent()
    {
        await EnsureCancelPoliciesAsync();
        var order = await BookPaidAsync();
        await MovePlayToHoursAheadAsync(order.BookingId, 13);

        await AssertApiStatusAsync(HttpStatusCode.OK,
            await StaffCancelAsync(await SeedStaffAsync(order.Court.BranchId), order.BookingId));

        await AssertPercentAsync(order.BookingId, 50m);
    }

    [Fact]
    public async Task CancelByEmailLink_RecordsThePercent()
    {
        await EnsureCancelPoliciesAsync();
        var order = await BookPaidAsync();
        var raw = await GiveCancelLinkAsync(order.BookingId);

        await AssertApiStatusAsync(HttpStatusCode.OK, await LinkCancelAsync(raw));

        await AssertPercentAsync(order.BookingId, 100m);
    }

    [Fact]
    public async Task PolicyChangedAfterTheCancel_DoesNotChangeTheRecordedPercent()
    {
        // Cancel_policies không có lịch sử: sửa chính sách sau khi hủy không được làm đổi (hay làm sai) bằng chứng của đơn đã hủy
        await EnsureCancelPoliciesAsync();
        var order = await BookPaidAsync();
        await MovePlayToHoursAheadAsync(order.BookingId, 1); // dưới mốc 2 giờ nhỏ nhất ⇒ 0 %
        await AssertApiStatusAsync(HttpStatusCode.OK, await CustomerCancelAsync(order.Customer, order.BookingId));
        await AssertPercentAsync(order.BookingId, 0m);

        var extra = new CancelPolicy
        {
            Id = Guid.NewGuid(), HoursBefore = 1, RefundPercent = 50m, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        await WithDbAsync(async db => { db.CancelPolicies.Add(extra); return await db.SaveChangesAsync(); });
        try
        {
            await AssertPercentAsync(order.BookingId, 0m);
            Assert.Empty(await ReadRefundsAsync(order.BookingId));
        }
        finally
        {
            await WithDbAsync(db => db.CancelPolicies.Where(p => p.Id == extra.Id).ExecuteDeleteAsync());
        }
    }

    // ───────────────────────── Hủy không theo chính sách: NULL ─────────────────────────

    [Fact]
    public async Task PaymentExpiryJob_LeavesThePercentNull()
    {
        var order = await BookPendingAsync();
        await WithDbAsync(async db =>
        {
            var expired = DateTime.UtcNow.AddSeconds(-1);
            await db.SlotLocks.Where(l => l.BookingId == order.BookingId).ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, expired));
            return await db.Invoices.Where(i => i.BookingId == order.BookingId).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.CreatedAt, DateTime.UtcNow.AddMinutes(-60))
                .SetProperty(i => i.ExpiresAt, (DateTime?)expired));
        });

        await RunPaymentExpiryJobAsync();

        var booking = await RequireBookingAsync(order.BookingId);
        Assert.Equal(BookingStatus.CANCELLED, booking.Status);
        Assert.Null(booking.CancelRefundPercent);
    }

    [Fact]
    public async Task ApprovalExpiryJob_LeavesThePercentNull()
    {
        var tadss = await GetTadssAsync();
        PendingApproval pending;
        using (await UseTadssAsync())
            pending = await CreatePendingApprovalAsync(tadss);
        await MoveApprovalExpiryAsync(pending.BookingId, DateTime.UtcNow.AddMinutes(-1));

        var factory = await GetFactoryAsync();
        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IBookingApprovalJob>().ExpireApprovalsAsync();

        var booking = await RequireBookingAsync(pending.BookingId);
        Assert.Equal(BookingStatus.CANCELLED, booking.Status);
        Assert.Null(booking.CancelRefundPercent);
    }

    [Fact]
    public async Task ManagerRejection_LeavesThePercentNull()
    {
        var tadss = await GetTadssAsync();
        using var _ = await UseTadssAsync();
        var pending = await CreatePendingApprovalAsync(tadss);
        var manager = await SeedManagerAsync(pending.Court.BranchId);
        tadss.ReplyOverride(pending.DecisionId, "REJECT", manager.Id.ToString(), Reason);

        await AssertApiStatusAsync(HttpStatusCode.OK, await RejectAsync(await CreateClientForAsync(manager), pending.BookingId));

        var booking = await RequireBookingAsync(pending.BookingId);
        Assert.Equal(BookingStatus.CANCELLED, booking.Status);
        Assert.Null(booking.CancelRefundPercent);
    }

    [Fact]
    public async Task TadssRejection_LeavesThePercentNull()
    {
        var tadss = await GetTadssAsync();
        var court = await SeedCourtAsync(200_000m);
        using (await UseTadssAsync())
        {
            tadss.RejectAnyBooking();
            var (call, _) = await BookAsync(court);
            await AssertStatusAsync(HttpStatusCode.BadRequest, call);
        }

        var booking = await FindBookingOnCourtAsync(court.CourtId);
        Assert.NotNull(booking);
        Assert.Equal(BookingStatus.CANCELLED, booking.Status);
        Assert.Equal(BookingCancelReason.POLICY_REJECTED, booking.CancelReason);
        Assert.Null(booking.CancelRefundPercent);
    }

    // ───────────────────────── Ràng buộc DB ─────────────────────────

    [Fact]
    public async Task Database_RejectsAPercentAboveOneHundred()
    {
        await EnsureCancelPoliciesAsync();
        var order = await BookPendingAsync();
        await AssertApiStatusAsync(HttpStatusCode.OK, await CustomerCancelAsync(order.Customer, order.BookingId));

        var error = await Assert.ThrowsAsync<PostgresException>(() => WithDbAsync(db => db.Bookings
            .Where(b => b.Id == order.BookingId).ExecuteUpdateAsync(s => s.SetProperty(b => b.CancelRefundPercent, (decimal?)101m))));

        Assert.Equal("chk_bookings_cancel_refund_percent", error.ConstraintName);
    }

    [Fact]
    public async Task Database_RejectsAPercentOnABookingThatIsNotCancelled()
    {
        var order = await BookPendingAsync();

        var error = await Assert.ThrowsAsync<PostgresException>(() => WithDbAsync(db => db.Bookings
            .Where(b => b.Id == order.BookingId).ExecuteUpdateAsync(s => s.SetProperty(b => b.CancelRefundPercent, (decimal?)50m))));

        Assert.Equal("chk_bookings_cancel_refund_percent", error.ConstraintName);
    }
}
