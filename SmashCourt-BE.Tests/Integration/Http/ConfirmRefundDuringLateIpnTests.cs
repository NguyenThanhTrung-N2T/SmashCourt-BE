using System.Net;
using SmashCourt_BE.Models.Entities;
using SmashCourt_BE.Models.Enums;

namespace SmashCourt_BE.Tests.Integration.Http;

/// <summary>
/// L3: nhân viên xác nhận hoàn tiền đúng lúc IPN của link cũ về. Đơn đã hủy (<c>CANCELLED_PENDING_REFUND</c>) có khoản hoàn của link mới;
/// link cũ P1 <c>FAILED</c> nhưng khách vẫn trả được. IPN chạy trước, tạo khoản hoàn thứ hai (đơn vẫn <c>CANCELLED_PENDING_REFUND</c>);
/// lệnh xác nhận đã đọc danh sách khoản hoàn trước khi khóa nên chỉ hoàn tất khoản đầu, đơn thành <c>CANCELLED_REFUNDED</c> còn một khoản
/// <c>PENDING</c> mà không màn nào xử lý được. Sau khi sửa: đọc khoản hoàn sau khi khóa ⇒ hoàn tất cả hai. Thứ tự đua dựng bằng
/// <see cref="BookingRowLockGate"/>.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Category", "Http")]
[Trait("Category", "Booking")]
public sealed class ConfirmRefundDuringLateIpnTests(PostgreSqlIntegrationFixture database, HttpTestHostFixture host)
    : PaymentCancellationTestBase(database, host)
{
    [Fact]
    [Trait("Catalog", "BE-IT-30")]
    public async Task ConfirmRefundWhileTheOldLinkIsPaid_CompletesBothRefunds()
    {
        await EnsureCancelPoliciesAsync();
        var order = await BookPendingAsync();
        var newLink = await StartPaymentAsync(order.Customer, order.BookingId);
        Assert.Equal(HttpStatusCode.OK, await IpnAsync(newLink.TransactionRef!, newLink.Amount));
        var staff = await SeedStaffAsync(order.Court.BranchId);
        await AssertApiStatusAsync(HttpStatusCode.OK, await StaffCancelAsync(staff, order.BookingId));
        Assert.Equal(BookingStatus.CANCELLED_PENDING_REFUND, (await RequireBookingAsync(order.BookingId)).Status);
        Assert.Single(await ReadRefundsAsync(order.BookingId));

        var factory = await GetFactoryAsync();
        await using var gate = await BookingRowLockGate.HoldAsync(factory.Services, order.BookingId);
        var ipn = IpnAsync(order.TransactionRef, order.Amount);
        await gate.WaitForBlockedAsync(1, ipn);
        var confirm = ConfirmRefundAsync(staff, order.BookingId);
        await gate.WaitForBlockedAsync(2, ipn, confirm);
        await gate.ReleaseAsync();

        Assert.Equal(HttpStatusCode.OK, await ipn);
        await AssertApiStatusAsync(HttpStatusCode.OK, await confirm);
        var booking = await RequireBookingAsync(order.BookingId);
        Assert.Equal(BookingStatus.CANCELLED_REFUNDED, booking.Status);
        // Cả hai khoản hoàn (mỗi Payment một khoản) đã hoàn tất, không khoản nào kẹt PENDING
        var refunds = await ReadRefundsAsync(order.BookingId);
        Assert.Equal(2, refunds.Count);
        Assert.All(refunds, r => Assert.Equal(RefundStatus.COMPLETED, r.Status));
        Assert.All(refunds, r => Assert.NotNull(r.ProcessedAt));
        // Cả hai Payment vẫn SUCCESS và đã hoàn đúng số tiền của mình
        Assert.Equal(2, booking.Invoice!.Payments.Count);
        Assert.All(booking.Invoice.Payments, p =>
        {
            Assert.Equal(PaymentTxStatus.SUCCESS, p.Status);
            Assert.Equal(200_000m, p.RefundedAmount);
        });
        var email = Assert.Single((await GetFactoryAsync()).Emails.To(order.Customer.Email), e => e.Subject.Contains("Xác nhận hoàn tiền"));
        Assert.Contains(400_000m.ToString("N0") + " VNĐ", email.Body);
    }
}
